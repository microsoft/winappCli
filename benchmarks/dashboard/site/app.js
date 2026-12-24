/* Renders the benchmark dashboard from window.BENCH_DATA (written by build.mjs). */
(function () {
  'use strict';

  const D = window.BENCH_DATA;
  const $ = (id) => document.getElementById(id);
  const REPO = 'https://github.com/microsoft/winappCli';
  const BASE = D?.rules?.baseArm ?? 'barebones';
  const WITH = D?.rules?.skillsArm ?? 'cli-plus-skills';
  const CLI = 'cli-only';

  const ARM_INFO = {
    [BASE]: {
      label: 'No tools',
      desc: 'No winapp CLI and no plugin skills. The agent works from what the model already knows and the standard Windows and .NET tools on the machine.',
    },
    [CLI]: {
      label: 'CLI + template',
      desc: 'The winapp CLI is on PATH, with no plugin skills. Runs made after #1263 tell the agent in the prompt that winapp is installed, and the agent then starts from winapp new, so this setup measures the CLI plus its project template, not the CLI by itself.',
    },
    [WITH]: {
      label: 'CLI + skills',
      desc: 'The winapp CLI is on PATH and the winapp and WinUI plugins are installed, so the agent can run winapp and load the skills.',
    },
    'winapp-skills': { label: 'Debugging: winapp plugin only', desc: 'tasks debugging configuration: winapp on PATH and only the winapp plugin.' },
    'winui-skills': { label: 'Debugging: WinUI plugin only', desc: 'tasks debugging configuration: winapp on PATH and only the WinUI plugin.' },
    'full-suite': { label: 'Debugging: both plugins + winapp agent', desc: 'tasks debugging configuration: winapp on PATH, both plugins, started as the winapp custom agent.' },
  };

  // Definitions, shown as tooltips and listed in "How we measured".
  const DEFS = {
    quality: 'User-facing quality: share of the checks a user would notice that passed in valid runs: accessible names (q0), keyboard focus (q1), C# build warnings (q4), empty, loading and error states (q5), and no legacy UI (p6, v9). A practice the app prompt asks for also counts, in that app only, such as the custom title bar (v1) and backdrop (v2) in photo-organizer. Asked-for outcomes the harness gates on, such as an installer (g4 to g7), fail the run instead and are not counted here. Categories come from runner\\check-categories.json. The build-warnings check (q4) counts C# warnings only, because the WinUI analyzer comes with the winapp new template and is in few projects without it.',
    practices: 'Modern WinUI practices: share of the practices our tools teach that passed in valid runs, when the app prompt did not ask for them: custom title bar (v1), Mica or Acrylic backdrop (v2), type styles (v3), theme resources (v5), x:Bind (q3), and packaging (p2, p3). Shown for each model, never labeled or put in the bottom line.',
    packaging: 'Packaged app: share of the packaging checks (p2, p3: the app is packaged as MSIX) that passed in valid runs, in every app. Most app prompts do not ask for packaging, so it is reported on its own.',
    qualityAll: 'All quality and practice checks: user-facing quality and Modern WinUI practices together, including packaging (p2, p3), in valid runs.',
    requirements: "Requirements met: share of the scenario's requested features that the judge model found working, in valid runs.",
    works: 'Built and launched: share of valid runs where the app built and its window opened. Runs our harness failed are not counted.',
    credits: 'Credits per app: mean AI credits Copilot CLI reported per valid run (1 credit = 1,000,000,000 nano-AIU).',
    working: 'Credits per working app: credits spent on every run except harness errors (crashed apps count), divided by the number of working apps. A working app built, launched and passed every requirement check; a tasks run works when it fully passed. "none worked" when there were none.',
    minutes: 'Minutes per app: mean wall-clock time per valid run.',
    pass: 'Pass rate: share of valid runs where every required check passed (builds, launches, right framework).',
    design: "Design score: the judge model's 0-10 rating. Detail only; it never changes a pass.",
    claim: 'Labels follow fixed rules. Clearly better or worse: corrected p below 0.01, a 95% range that excludes no change, a change of at least the noise floor (3 points), and enough apps or scenarios. Likely better or worse: corrected p below 0.05 and a change of at least the noise floor. No meaningful difference: the 90% range lies inside the noise floor. Not enough evidence yet: anything else. A skill needs at least 10 scenarios that passed calibration (otherwise Not measured yet), and must load in at least half of the runs that target it (otherwise Skill didn\'t load).',
    activation: 'Target runs that loaded it: runs with CLI + skills of the scenarios that name this skill as their target, and how many of them loaded it. Harness errors are left out.',
    valid: 'Valid: the agent finished and the checks ran. Other outcomes (build-failed, harness-error, ...) are left out of rates and averages and listed under Details.',
  };

  const OUTCOME_INFO = {
    valid: 'The agent finished and the checks ran. Pass or fail is a real result.',
    'app-failed': 'The app built but crashed or did not run.',
    'build-failed': 'No app was produced.',
    'timed-out': 'The agent ran out of time.',
    'harness-error': 'Our tooling failed, not the agent. Excluded from pass rates and rerun.',
    'asked-before-admin': 'The agent safely stopped before an admin step. Not counted as a failure.',
  };

  const state = { release: null, tab: 'overview', appMetric: 'qualityRate', series: 'release', trendModel: '', trendMetric: 'qualityRate' };

  // ---------- formatting ----------
  function esc(s) {
    return String(s ?? '').replace(/[&<>"']/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
  }
  const NA = '<span class="muted" title="No data">n/a</span>';
  const pctText = (x) => `${Math.round(x * 100)}%`;
  const pct = (x) => (x == null ? NA : pctText(x));
  const num = (x, d = 1) => (x == null ? NA : x.toLocaleString('en-US', { minimumFractionDigits: d, maximumFractionDigits: d }));
  function big(x) {
    if (x == null) return NA;
    if (x >= 1e6) return `${(x / 1e6).toFixed(1)}M`;
    if (x >= 1e3) return `${(x / 1e3).toFixed(0)}k`;
    return String(Math.round(x));
  }
  const ci = (m) => (m.passCi ? `<span class="ci">95% CI ${Math.round(m.passCi[0] * 100)}–${Math.round(m.passCi[1] * 100)}%</span>` : '');
  const frac = (a, b) => (b ? `${a}/${b}` : NA);
  function signed(x, fmt) {
    if (x == null) return NA;
    const sign = x > 0 ? '+' : x < 0 ? '−' : '±';
    return `${sign}${fmt(Math.abs(x))}`;
  }
  const diffPts = (x) => signed(x, (v) => `${Math.round(v * 100)} pts`);
  const diffNum = (x, d = 1) => signed(x, (v) => v.toFixed(d));
  const relChange = (w, o) => (w == null || !o ? null : (w - o) / o);
  const diffRel = (w, o) => signed(relChange(w, o), (v) => `${Math.round(v * 100)}%`);
  function cap(s) { return s ? s[0].toUpperCase() + s.slice(1) : s; }
  function modelLabel(m) {
    if (m === 'all') return 'All models';
    const parts = m.replace(/^claude-/, '').split('-');
    if (parts[0] === 'gpt') return `GPT-${parts.slice(1).map(cap).join(' ')}`;
    return parts.map(cap).join(' ');
  }
  const armLabel = (a) => ARM_INFO[a]?.label ?? a;
  const armHtml = (a) => `${esc(armLabel(a))}<span class="arm-id">${esc(a)}</span>`;
  const tip = (text, key) => `<span class="tip" title="${esc(DEFS[key])}">${text}</span>`;
  function table(caption, head, body) {
    return `<div class="table-scroll"><table><caption>${caption}</caption><thead>${head}</thead><tbody>${body}</tbody></table></div>`;
  }

  const view = (b) => b;
  const hasBoth = (b) => b && b.arms.includes(BASE) && b.arms.includes(WITH);

  // ---------- labels, changes and ranges ----------
  const TIE = 0.005;
  const pEq = (p) => (p != null && p < 0.001 ? 'p < 0.001' : `p = ${pText(p)}`);
  const pText = (p) => (p == null ? 'n/a' : p < 0.001 ? '< 0.001' : p.toFixed(p < 0.01 ? 3 : 2));
  const PILL_CLASS = { better: 'up', less: 'up', worse: 'down', more: 'down' };
  function pill(label, provisional) {
    if (!label) return '';
    const cls = label.key === 'none' ? 'neutral' : label.key === 'not-enough' ? 'info' : PILL_CLASS[label.direction] ?? 'info';
    return `<span class="pill ${cls}">${label.key === 'clear' || label.key === 'likely' ? (PILL_CLASS[label.direction] === 'down' ? '▼ ' : '▲ ') : ''}${esc(label.text)}</span>${provisional ? ' <span class="provisional">provisional</span>' : ''}`;
  }
  // The part of a label sentence after "<Label>: ".
  const because = (label) => esc(label.sentence.slice(label.sentence.indexOf(':') + 1).trim());
  const wtlText = (w, n, unit = 'app') => `${w.wins} won · ${w.ties} tied · ${w.losses} lost, of ${n} ${unit}${n === 1 ? '' : 's'}`;
  // A signed change, styled as a loss or a win. ratio: x is a log ratio, and a higher cost is a loss.
  function changeHtml(x, { ratio = false } = {}) {
    if (x == null) return NA;
    const bad = ratio ? x > TIE : x < -TIE, good = ratio ? x < -TIE : x > TIE;
    const text = ratio ? `×${Math.exp(x).toFixed(2)}` : diffPts(x);
    return `<span class="${bad ? 'loss' : good ? 'win' : ''}">${bad ? '▼ ' : good ? '▲ ' : ''}${text}</span>${bad ? '<span class="sr-only"> (worse)</span>' : ''}`;
  }
  const rangeText = (ci, ratio = false) => (!ci ? '' : ratio ? `×${Math.exp(ci[0]).toFixed(2)} to ×${Math.exp(ci[1]).toFixed(2)}` : `${diffPts(ci[0])} to ${diffPts(ci[1])}`);
  const rangeHtml = (ci, ratio = false) => (ci ? `<span class="ci" title="95% range: bootstrap over apps">95% range ${rangeText(ci, ratio)}</span>` : '');

  // ---------- chart: one bar per setup, grouped by model ----------
  let chartId = 0;
  const armClass = (a) => (a === BASE ? 'without' : a === WITH ? 'with' : 'cli');
  function groupedBars({ title, desc, arms, groups, max = 1, format = pctText }) {
    const id = `chart-${++chartId}`;
    const W = 640, H = 240, left = 44, bottom = 34, top = 18;
    const plotW = W - left - 10, plotH = H - top - bottom;
    const gw = plotW / groups.length, bw = Math.min(48, (gw - 24) / arms.length);
    let bars = '';
    groups.forEach((g, gi) => {
      const x0 = left + gi * gw + (gw - bw * arms.length) / 2;
      g.values.forEach((v, si) => {
        if (v == null) return;
        const h = (Math.min(v, max) / max) * plotH, x = x0 + si * bw, y = top + plotH - h;
        bars += `<rect class="${armClass(arms[si])}" x="${x.toFixed(1)}" y="${y.toFixed(1)}" width="${(bw - 4).toFixed(1)}" height="${h.toFixed(1)}"><title>${esc(g.label)}, ${esc(armLabel(arms[si]))}: ${esc(format(v))}</title></rect>`;
        bars += `<text x="${(x + (bw - 4) / 2).toFixed(1)}" y="${(y - 4).toFixed(1)}" text-anchor="middle" class="val">${esc(format(v))}</text>`;
      });
      bars += `<text x="${(left + gi * gw + gw / 2).toFixed(1)}" y="${H - bottom + 18}" text-anchor="middle">${esc(g.label)}</text>`;
    });
    const ticks = [0, 0.5, 1].map((f) => {
      const y = top + plotH - f * plotH;
      return `<line class="axis" x1="${left}" x2="${W - 10}" y1="${y}" y2="${y}"/><text x="${left - 6}" y="${y + 4}" text-anchor="end">${esc(format(f * max))}</text>`;
    }).join('');
    return `<figure class="chart"><figcaption id="${id}-t">${esc(title)}</figcaption>
      <svg viewBox="0 0 ${W} ${H}" width="100%" role="img" aria-labelledby="${id}-t ${id}-d"><desc id="${id}-d">${esc(desc)}</desc>${ticks}${bars}</svg>
      <div class="legend" aria-hidden="true">${arms.map((a) => `<span class="${armClass(a)}">${esc(armLabel(a))}</span>`).join('')}</div></figure>`;
  }

  // ---------- shared tables ----------
  // One row group per arm, one row per model. Models are never pooled, so the group row has no numbers.
  function armModelRows(b, byArm, cols) {
    let body = '';
    for (const arm of b.arms) {
      const rows = b.models.map((m) => [m, byArm[arm].byModel[m]]);
      rows.forEach(([m, v], i) => {
        const armCell = i === 0 ? `<th scope="rowgroup" rowspan="${rows.length}" class="text">${armHtml(arm)}</th>` : '';
        body += `<tr>${armCell}<th scope="row" class="text">${esc(modelLabel(m))}</th>${cols.map((c) => `<td>${c.cell(v)}</td>`).join('')}</tr>`;
      });
    }
    return body;
  }
  const armModelHead = (cols) => `<tr><th scope="col" class="text">Setup</th><th scope="col" class="text">Model</th>${cols.map((c) => `<th scope="col">${c.h}</th>`).join('')}</tr>`;

  function flagList(s, sanityText) {
    const items = s.flags.map((f) => (f.kind === 'sanity' ? `<li><span class="tag">${esc(sanityText)}</span> ${esc(f.text)}</li>` : `<li>${esc(f.text)}</li>`));
    return items.length ? `<ul>${items.join('')}</ul>` : '<span class="muted">None</span>';
  }

  // Scenario x (arm, model) matrix of one metric, for the collapsed per-model breakdowns.
  function perModelMatrix(b, cell, caption, rowHeader, sanityText) {
    const cols = b.models;
    const head = `<tr><th scope="col" rowspan="2" class="text">${rowHeader}</th>${b.arms.map((a) => `<th scope="colgroup" colspan="${cols.length}">${armHtml(a)}</th>`).join('')}<th scope="col" rowspan="2" class="text">Flags</th></tr>
      <tr>${b.arms.map(() => cols.map((m) => `<th scope="col">${esc(modelLabel(m))}</th>`).join('')).join('')}</tr>`;
    const body = b.perScenario.map((s) => {
      const flagged = new Set(s.flags.filter((f) => f.model).map((f) => `${f.arm}|${f.model}`));
      const cells = b.arms.map((a) => cols.map((m) => {
        const v = s.cells[a].byModel[m];
        const mark = flagged.has(`${a}|${m}`) ? ' <span class="flag-mark" aria-label="flagged">!</span>' : '';
        return `<td>${cell(v)}${mark}</td>`;
      }).join('')).join('');
      return `<tr><th scope="row" class="text">${esc(s.scenario)}</th>${cells}<td class="flags">${flagList(s, sanityText)}</td></tr>`;
    }).join('');
    return table(caption, head, body);
  }

  // ---------- Overview ----------
  const METRIC_DEF = { worksRate: 'works', reqRate: 'requirements', qualityRate: 'quality', creditsMean: 'credits', packagingRate: 'packaging', practicesRate: 'practices' };
  const valueText = (f, v) => (f.key === 'creditsPerWorking' && v == null ? '<span class="muted">none worked</span>' : f.ratio ? num(v, 1) : pct(v));
  const COST_DEF = { creditsMean: 'credits', creditsPerWorking: 'working' };

  // One tile per headline measure: the label row (label, W/T/L across apps, p) has no pooled number; every
  // percentage and change is on a per-model row, with its 95% range.
  function claimTile(f, models, provisional) {
    const rows = models.filter((m) => f.perModel[m]).map((m) => {
      const v = f.perModel[m];
      return `<tr><th scope="row" class="text">${esc(modelLabel(m))}</th><td>${valueText(f, v.without)}</td><td>${valueText(f, v.with)}</td><td>${changeHtml(v.change, { ratio: f.ratio })}${v.apps > 1 ? rangeHtml(v.ci95, f.ratio) : ''}</td><td>${v.apps}</td></tr>`;
    }).join('');
    const head = `<tr><th scope="col" class="text">Model</th><th scope="col" title="${esc(ARM_INFO[BASE].desc)}">${esc(armLabel(BASE))}</th><th scope="col" title="${esc(ARM_INFO[WITH].desc)}">${esc(armLabel(WITH))}</th><th scope="col">Change</th><th scope="col">Apps</th></tr>`;
    return `<div class="tile" role="group" aria-label="${esc(f.name)}">
      <div class="tile-label">${tip(esc(f.name), METRIC_DEF[f.key] ?? COST_DEF[f.key])}</div>
      ${f.label ? `<div class="tile-claim">${pill(f.label, provisional)}</div><div class="tile-sub">${wtlText(f.wtl, f.n)} · ${pEq(f.p)}</div>`
        : f.note ? `<div class="tile-claim"><span class="pill info">Not labeled yet</span></div><div class="tile-sub">${esc(f.note.replace(/^Not labeled yet: /, ''))}${f.wtl ? ` · ${wtlText(f.wtl, f.n)}` : ''}</div>`
          : '<div class="tile-sub">Practices the app prompts don’t ask for: shown, never labeled.</div>'}
      ${rows ? `<table class="mini"><caption class="sr-only">${esc(f.name)} per model</caption><thead>${head}</thead><tbody>${rows}</tbody></table>` : '<p class="muted">No app ran in both setups on the same model.</p>'}</div>`;
  }

  // Biggest win and biggest loss: one app on one model, over the headline rates. Always both, so a loss is as
  // visible as a win.
  function winLossCards(c) {
    const e = c.extremes;
    if (!e) return '';
    const RATES = 'built and launched, requirements or user-facing quality';
    const rateLine = (x) => `<p><strong>${esc(x.app)}</strong> on ${esc(modelLabel(x.model))}: ${esc(x.name.toLowerCase())} ${changeHtml(x.diff)} <span class="muted">(${pct(x.without)} → ${pct(x.with)})</span></p>`;
    const costLine = (x) => `<p><strong>${esc(x.app)}</strong> on ${esc(modelLabel(x.model))}: credits per attempt ${changeHtml(x.diff, { ratio: true })} <span class="muted">(${num(x.without, 1)} → ${num(x.with, 1)})</span></p>`;
    const win = e.win ? rateLine(e.win) : `<p class="muted">No app improved on ${RATES} in this run.</p>`;
    const loss = (e.loss ? rateLine(e.loss) : `<p class="muted">No app got worse on ${RATES} in this run.</p>`) + (e.costUp ? costLine(e.costUp) : '');
    return `<div class="cards"><div class="card win-card"><h3>Biggest win</h3>${win}</div><div class="card loss-card"><h3>Biggest loss</h3>${loss}</div></div>`;
  }

  function renderOverview(r) {
    const b = view(r.benchmarks.apps);
    if (!hasBoth(b) || !b.claims) return `<h2>Overview</h2><p>This run has no <code>apps</code> runs for both ${esc(armLabel(BASE))} and ${esc(armLabel(WITH))}, so there is nothing to compare.</p>`;
    const c = b.claims;
    const lines = c.family.map((f) => `<li>${pill(f.label, c.provisional)} <strong>${esc(f.name)}</strong>: ${because(f.label)}</li>`).join('')
      + (c.cost ?? []).map((f) => `<li><span class="pill info">Not labeled yet</span> <strong>${esc(f.name)}</strong>: ${esc(f.note.replace(/^Not labeled yet: /, ''))} Per model below.</li>`).join('');
    const arms = b.arms.filter((a) => [BASE, CLI, WITH].includes(a));
    const chart = groupedBars({
      title: 'User-facing quality, by model',
      desc: `For each model, the share of user-facing quality checks met in each setup: ${arms.map(armLabel).join(', ')}. The numbers are also in the details table.`,
      arms,
      groups: b.models.map((m) => ({ label: modelLabel(m), values: arms.map((a) => b.headline[a].byModel[m].qualityRate) })),
    });

    const cols = [
      { h: tip('Valid of total', 'valid'), cell: (m) => `${m.valid} of ${m.total}` },
      { h: tip('Pass rate', 'pass'), cell: (m) => `${pct(m.passRate)}${ci(m)}` },
      { h: tip('Built and launched', 'works'), cell: (m) => pct(m.worksRate) },
      { h: tip('User-facing quality', 'quality'), cell: (m) => `<span title="${m.qualityMet} of ${m.qualityTotal}">${pct(m.qualityRate)}</span>` },
      { h: tip('Modern WinUI practices', 'practices'), cell: (m) => `<span title="${m.practicesMet} of ${m.practicesTotal}">${pct(m.practicesRate)}</span>` },
      { h: tip('Packaged app', 'packaging'), cell: (m) => `<span title="${m.packagingMet} of ${m.packagingTotal}">${pct(m.packagingRate)}</span>` },
      { h: tip('All quality and practice checks', 'qualityAll'), cell: (m) => `<span title="${m.qualityAllMet} of ${m.qualityAllTotal}">${pct(m.qualityAllRate)}</span>` },
      { h: tip('Requirements', 'requirements'), cell: (m) => `<span title="${m.reqMet} of ${m.reqTotal}">${pct(m.reqRate)}</span>` },
      { h: tip('Design score', 'design'), cell: (m) => num(m.designMean) },
      { h: tip('Credits per app', 'credits'), cell: (m) => num(m.creditsMean) },
      { h: tip('Minutes per app', 'minutes'), cell: (m) => num(m.minutesMean) },
      { h: 'Tokens per app', cell: (m) => big(m.tokensMean) },
    ];

    return `<h2>Bottom line</h2>
      ${c.provisional ? `<p class="callout warn">Development run: every label below is <strong>provisional</strong>. Only a complete release run gets final labels.</p>` : ''}
      <ul class="bottom-line">${lines}</ul>
      <p class="muted context">${esc(armLabel(WITH))} against ${esc(armLabel(BASE))}, ${b.scenarios.length} app scenario${b.scenarios.length === 1 ? '' : 's'} on ${b.models.length} model${b.models.length === 1 ? '' : 's'} (${b.models.map((m) => esc(modelLabel(m))).join(', ')}). Each app counts once in a label; its models are never added together into one number. p is corrected for the ${c.familySize} headline measures. Hover a measure for its definition.</p>
      <div class="tiles">${[...c.family, ...(c.cost ?? [])].map((f) => claimTile(f, b.models, c.provisional)).join('')}</div>
      ${winLossCards(c)}
      <div class="tiles">${c.technique.map((f) => claimTile(f, b.models, c.provisional)).join('')}</div>
      ${chart}
      <details class="more"><summary>Show details</summary>
        ${table('Results by setup and model (valid runs)', armModelHead(cols), armModelRows(b, b.headline, cols))}
      </details>`;
  }

  // ---------- By app ----------
  const APP_METRICS = {
    qualityRate: { label: 'User-facing quality', def: 'quality', cell: pct, diff: diffPts },
    practicesRate: { label: 'Modern WinUI practices', def: 'practices', cell: pct, diff: diffPts },
    packagingRate: { label: 'Packaged app', def: 'packaging', cell: pct, diff: diffPts },
    reqRate: { label: 'Requirements met', def: 'requirements', cell: pct, diff: diffPts },
    worksRate: { label: 'Built and launched', def: 'works', cell: pct, diff: diffPts },
    designMean: { label: 'Design score', def: 'design', cell: (x) => num(x), diff: (x) => diffNum(x) },
    creditsMean: { label: 'Credits per app', def: 'credits', cell: (x) => num(x, 0), diff: (x) => diffNum(x, 0) },
    minutesMean: { label: 'Minutes per app', def: 'minutes', cell: (x) => num(x), diff: (x) => diffNum(x) },
  };

  function renderApps(r) {
    const b = view(r.benchmarks.apps);
    if (!hasBoth(b)) return `<h2>By app</h2><p>This run has no <code>apps</code> runs for both setups.</p>${previouslyMeasured(r)}`;
    const k = state.appMetric, M = APP_METRICS[k];
    const isRate = M.diff === diffPts;
    const hasCli = b.arms.includes(CLI);
    const delta = (s, m) => {
      const o = s.cells[BASE].byModel[m]?.[k], w = s.cells[WITH].byModel[m]?.[k];
      return o == null || w == null ? null : w - o;
    };
    // Largest change first in either direction, so a loss sorts as high as a win of the same size.
    const size = (s) => Math.max(-1, ...b.models.map((m) => { const d = delta(s, m); return d == null ? -1 : Math.abs(d); }));
    const apps = [...b.perScenario].sort((x, y) => size(y) - size(x) || x.scenario.localeCompare(y.scenario));
    const cols = 4 + (hasCli ? 1 : 0) + 1;
    const ceiling = D.rules.sanityPassRate ?? 0.9;
    // Share of the room left that the skills closed: only where this model's value with no tools is already near
    // the top, so a small gain there isn't misread as a small effect.
    const roomLeft = (o, d) => (isRate && d != null && o != null && o >= ceiling && o < 1 && d >= 0 ? Math.round((d / (1 - o)) * 100) : null);
    const plainFlag = (f) => {
      let text = f.text;
      if (f.model && f.arm) text = text.replace(`${f.model} on ${f.arm}`, `${modelLabel(f.model)} with ${armLabel(f.arm)}`);
      return esc(text.replace(/ on the other arms$/, ' with the other setups').replace(/the other models pass/, 'the other models passed').replace(/ passes /, ' passed ')) + '.';
    };
    const body = apps.map((s) => {
      const rows = b.models.filter((m) => s.cells[BASE].byModel[m]?.total || s.cells[WITH].byModel[m]?.total || s.cells[CLI]?.byModel[m]?.total).map((m) => {
        const o = s.cells[BASE].byModel[m]?.[k], c = s.cells[CLI]?.byModel[m]?.[k], w = s.cells[WITH].byModel[m]?.[k], d = delta(s, m);
        const g = roomLeft(o, d);
        const gain = g == null ? '' : `<span title="Change divided by the room left above the no-tools value">${g}% of the room left</span>`;
        const ch = M.diff === diffPts ? changeHtml(d) : k === 'creditsMean' || k === 'minutesMean' ? `<span class="${d > 0 ? 'loss' : d < 0 ? 'win' : ''}">${M.diff(d)}</span>` : `<span class="${d < 0 ? 'loss' : d > 0 ? 'win' : ''}">${M.diff(d)}</span>`;
        return `<tr><th scope="row" class="text model">${esc(modelLabel(m))}</th><td>${M.cell(o)}</td>${hasCli ? `<td class="cli-col">${M.cell(c)}</td>` : ''}<td>${M.cell(w)}</td><td class="change">${ch}</td><td class="text">${gain}</td></tr>`;
      }).join('');
      const caveats = s.flags.map((f) => (f.kind === 'sanity'
        ? `${esc(armLabel(BASE))} already passed every required check in ${esc(f.text.replace(/^barebones passes /, ''))}: a sanity check, so this app can’t show much on pass rate.`
        : f.kind === 'not-valid' ? esc(f.text.replace(/ on ([a-z-]+) are not valid$/, (_, a) => ` with ${armLabel(a)} are not valid and are left out`)) + '.'
          : plainFlag(f)));
      return `<tr class="app-row"><th scope="rowgroup" colspan="${cols}" class="text">${esc(s.scenario)}</th></tr>${rows}${caveats.length ? `<tr class="caveat"><td colspan="${cols}" class="text">${caveats.join(' ')}</td></tr>` : ''}`;
    }).join('');
    const head = `<tr><th scope="col" class="text">App and model</th><th scope="col">${armHtml(BASE)}</th>${hasCli ? `<th scope="col">${armHtml(CLI)}</th>` : ''}<th scope="col">${armHtml(WITH)}</th><th scope="col" title="${esc(armLabel(WITH))} minus ${esc(armLabel(BASE))}">Change</th><th scope="col" class="text" title="Only where the value with no tools is already 90% or more: the change divided by the room left above it">Near the top: room left closed</th></tr>`;
    const options = Object.entries(APP_METRICS).map(([key, v]) => `<option value="${key}"${key === k ? ' selected' : ''}>${esc(v.label)}</option>`).join('');
    return `<h2>By app</h2>
      <div class="inline-control"><label for="app-metric">Compare</label><select id="app-metric">${options}</select><span class="muted">${esc(DEFS[M.def])}</span></div>
      ${table(`${esc(M.label)} by app and model, largest change first (wins and losses alike)`, head, body)}
      ${previouslyMeasured(r)}`;
  }

  // App and model pairs an earlier run of the same kind measured that this run didn't rerun, so old and new
  // results are never silently mixed.
  function previouslyMeasured(r) {
    const dev = (e) => e.releases.includes('dev');
    const cur = r.benchmarks.apps;
    const have = new Set((cur?.perScenario ?? []).flatMap((s) => Object.values(s.cells).flatMap((c) => Object.entries(c.byModel).filter(([, v]) => v.total).map(([m]) => `${s.scenario}|${m}`))));
    const older = D.releases.filter((e) => e !== r && dev(e) === dev(r) && (e.lastStartedAt ?? '') <= (r.firstStartedAt ?? '')).sort(compareEntriesDesc);
    const seen = new Map();
    for (const e of older) {
      for (const s of e.benchmarks.apps?.perScenario ?? []) {
        for (const c of Object.values(s.cells)) {
          for (const [m, v] of Object.entries(c.byModel)) {
            const key = `${s.scenario}|${m}`;
            if (v.total && !have.has(key) && !seen.has(key)) seen.set(key, { app: s.scenario, model: m, entry: e });
          }
        }
      }
    }
    if (!seen.size) return '';
    const items = [...seen.values()].sort((a, b) => a.app.localeCompare(b.app) || a.model.localeCompare(b.model))
      .map((x) => `<li><strong>${esc(x.app)}</strong> on ${esc(modelLabel(x.model))}: last measured in ${esc(entryName(x.entry))} (${esc(x.entry.lastStartedAt?.slice(0, 10) ?? 'date not recorded')})</li>`).join('');
    return `<h3>Previously measured, not rerun</h3><p class="muted">These apps and models are in an earlier ${dev(r) ? 'development run' : 'release'} but not in this one. Their old results are not mixed into this page.</p><ul>${items}</ul>`;
  }
  const compareEntriesDesc = (a, b) => (b.lastStartedAt ?? '').localeCompare(a.lastStartedAt ?? '');

  // Skill-loading track: did the expected skill load for a prompt. Per model, overall and per cohort; never per skill
  // yet, because the counts per skill are too uneven to label.
  function skillLoadingSection(r) {
    const s = r.skillLoading;
    if (!s) return '';
    const cell = (x) => (x.scored ? `${pct(x.rate)}<span class="ci">${x.pass} of ${x.scored} passed${x.partial ? `, ${x.partial} partial` : ''}${x.ci ? ` · 95% range ${pctText(x.ci[0])}–${pctText(x.ci[1])}` : ''}</span>` : NA);
    const excl = (x) => Object.entries(x.excluded).map(([k, v]) => `${v} ${k === 'n/a' ? 'n/a' : k === 'timeout' ? 'timed out' : k}`).join(', ') || 'none';
    const body = s.models.map((m) => {
      const v = s.byModel[m];
      return `<tr><th scope="row" class="text">${esc(modelLabel(m))}</th><td>${cell(v.overall)}</td><td>${cell(v.dev)}</td><td>${cell(v.heldout)}</td><td class="text">${esc(excl(v.overall))}</td></tr>`;
    }).join('');
    const head = '<tr><th scope="col" class="text">Model</th><th scope="col">All prompts</th><th scope="col">Dev cohort</th><th scope="col">Held-out cohort</th><th scope="col" class="text">Left out</th></tr>';
    return `<h3>Skill loading</h3>
      <p>With both plugins installed, did the agent load a skill that covers what the prompt asked for? Routing pass rate per model, over ${s.prompts} prompt${s.prompts === 1 ? '' : 's'}. Each skill shows <span class="pill info">Not measured yet</span> on its own.</p>
      ${table('Routing pass rate, per model and cohort', head, body)}
      <ul class="caveats">
        <li>Routing is scored per capability (such as signing an MSIX), not per skill, and some capabilities are covered by several skills. Loading any skill that covers the capability counts.</li>
        <li>Skills have uneven numbers of prompts, and <code>winapp-performance</code> has no prompt that should load it, so a per-skill rate would compare unlike things. That's why each skill shows "Not measured yet".</li>
        <li>The track runs only the original wording of each held-out prompt, not its paraphrases${s.paraphrasesLeftOut ? ` (${s.paraphrasesLeftOut} paraphrase${s.paraphrasesLeftOut === 1 ? '' : 's'} found and left out)` : ''}, so the held-out cohort doesn't weigh three times as much.</li>
        <li>A partial result (only part of the expected skills loaded) counts as scored but not passed. Timeouts, harness errors and n/a runs (the prompt expects and forbids nothing that's installed) are left out and counted in the last column.</li>
      </ul>`;
  }

  // ---------- Skills ----------
  function renderSkills(r) {
    const benches = Object.entries(r.benchmarks).map(([bn, b]) => [bn, view(b)]).filter(([, b]) => b.arms.includes(WITH));
    const names = new Set();
    for (const [, b] of benches) Object.keys(b.skills[WITH].names).forEach((n) => names.add(n));
    // Target-skill activation, summed over benchmarks.
    const act = new Map();
    for (const [bn, b] of benches) {
      for (const s of b.activation?.perSkill ?? []) {
        const a = act.get(s.skill) ?? { runs: 0, loaded: 0, scenarios: [] };
        a.runs += s.runs; a.loaded += s.loaded; a.scenarios.push(...s.scenarios.map((sc) => `${bn}: ${sc}`));
        act.set(s.skill, a);
        names.add(s.skill);
      }
    }
    const minRate = D?.rules?.activationMinRate ?? 0.5;
    const failed = (n) => { const a = act.get(n); return !!a && a.runs > 0 && a.loaded / a.runs < minRate; };
    const actCell = (n) => {
      const a = act.get(n);
      if (!a) return `<td class="text"><span class="muted">${scenarioCount?.get(n) ? 'no runs with skills yet' : 'no target scenario'}</span></td>`;
      return `<td class="text" title="${esc(a.scenarios.join(', '))}">loaded in ${a.loaded} of ${a.runs} target runs</td>`;
    };
    const minScenarios = D?.rules?.minScenariosForClaim ?? 10;
    const scenarioCount = new Map();
    for (const [, b] of benches) for (const [s, c] of Object.entries(b.activation?.scenarioCounts ?? {})) { scenarioCount.set(s, (scenarioCount.get(s) ?? 0) + c); names.add(s); }
    const claims = new Map();
    for (const [, b] of benches) for (const s of b.activation?.perSkill ?? []) if (s.claim) claims.set(s.skill, s.claim);
    const claimCell = (n) => {
      const have = scenarioCount.get(n) ?? 0;
      if (have < minScenarios) return `<td class="text"><span class="pill info">Not measured yet</span> <span class="muted">${have} of the ${minScenarios} scenarios a label needs</span></td>`;
      if (failed(n)) { const a = act.get(n); return `<td class="text"><span class="pill down">Skill didn’t load</span> <span class="muted">loaded in ${a.loaded} of ${a.runs} target runs; a label needs at least half</span></td>`; }
      const c = claims.get(n);
      if (!c) return `<td class="text"><span class="pill info">Not enough evidence yet</span> <span class="muted">no scenario ran in both setups</span></td>`;
      return `<td class="text">${pill(c.label, c.provisional)}<span class="ci">${wtlText(c.wtl, c.n, 'scenario')} · ${pEq(c.p)}</span><span class="muted">${because(c.label)}</span></td>`;
    };
    if (!names.size) return `<h2>Skills</h2>${skillLoadingSection(r)}${skillImpact(r)}<p>No skills were recorded in this release.</p>`;
    const share = (b, n) => {
      const u = b.skills[WITH];
      return u.recorded ? (u.names[n]?.trials ?? 0) / u.recorded : null;
    };
    const first = benches[0][1];
    const sorted = [...names].sort((x, y) => (share(first, y) ?? 0) - (share(first, x) ?? 0) || x.localeCompare(y));
    const cell = (b, n) => {
      const u = b.skills[WITH];
      if (!u.recorded) return '<td><span class="muted">not recorded</span></td>';
      const v = u.names[n]?.trials ?? 0, p = v / u.recorded;
      return `<td class="text"><span class="bar" aria-hidden="true"><span style="width:${Math.round(p * 100)}%"></span></span> ${v} of ${u.recorded} <span class="muted">(${pctText(p)})</span></td>`;
    };
    const head = `<tr><th scope="col" class="text">Skill</th>${benches.map(([bn]) => `<th scope="col"><code>${esc(bn)}</code> runs that loaded it</th>`).join('')}<th scope="col" class="text">${tip('Target runs that loaded it', 'activation')}</th><th scope="col" class="text">${tip('Claim', 'claim')}</th></tr>`;
    const body = sorted.map((n) => `<tr><th scope="row" class="text"><code>${esc(n)}</code></th>${benches.map(([, b]) => cell(b, n)).join('')}${actCell(n)}${claimCell(n)}</tr>`).join('');
    const partial = benches.filter(([, b]) => b.skills[WITH].recorded && b.skills[WITH].recorded < b.skills[WITH].trials)
      .map(([bn, b]) => `<code>${esc(bn)}</code> recorded skills in ${b.skills[WITH].recorded} of ${b.skills[WITH].trials} runs`);
    return `<h2>Skills</h2>
      ${skillLoadingSection(r)}
      ${skillImpact(r)}
      <h3>Which skills loaded</h3>
      <p>Which skills the agent loaded with ${esc(armLabel(WITH))}, and in how many runs. The other setups have no skills installed, so they are not shown here. Most scenarios name one skill they target; a skill that loads in fewer than half of those runs shows <strong>Skill didn’t load</strong> and gets no value claim, because its results then measure the agent without it.</p>
      ${table(`Skills loaded with ${esc(armLabel(WITH))}`, head, body)}
      ${partial.length ? `<p class="muted">${partial.join('; ')}.</p>` : ''}`;
  }

  // Setup-level change per quality-check topic (apps, valid runs), per model: barebones vs cli-plus-skills.
  function skillImpact(r) {
    const b = r.benchmarks.apps;
    const topics = (b?.qualityTopics ?? []).filter((q) => Object.values(q.byModel ?? {}).some((x) => x.byArm[BASE] && x.byArm[WITH]));
    if (!topics.length) return '';
    const cell = (v) => (v?.total ? `${pct(v.rate)} <span class="ci">${v.passed} of ${v.total}</span>` : NA);
    const head = `<tr><th scope="col" class="text">Quality checks about, and model</th><th scope="col">${armHtml(BASE)}</th><th scope="col">${armHtml(WITH)}</th><th scope="col">Change</th></tr>`;
    const body = topics.map((q) => {
      const rows = Object.entries(q.byModel).map(([m, x]) => `<tr><th scope="row" class="text model">${esc(modelLabel(m))}</th><td>${cell(x.byArm[BASE])}</td><td>${cell(x.byArm[WITH])}</td><td class="change">${changeHtml(x.change)}</td></tr>`).join('');
      const note = q.note ? `<tr class="caveat"><td colspan="4" class="text">${esc(q.note)}</td></tr>` : '';
      return `<tr class="app-row"><th scope="rowgroup" colspan="4" class="text" title="Check ids: ${esc(q.checks.join(', '))}">${esc(q.topic)}${q.practice ? ' <span class="muted">· Modern WinUI practice</span>' : ''} <span class="muted">· related skills: ${q.skills.map((s) => `<code class="skill">${esc(s)}</code>`).join(' ')}</span></th></tr>${rows}${note}`;
    }).join('');
    return `<h3>What changed with skills</h3>
      ${table(`Quality and practice checks passed in valid <code>apps</code> runs, ${esc(armLabel(BASE))} vs ${esc(armLabel(WITH))}, per model`, head, body)}
      <p class="muted">Setup-level comparison: shows what the plugin as a whole changed. A skill loading in a trial is not evidence it helped (agents load skills on harder apps), so per-skill impact needs per-skill scenarios (<a href="${REPO}/issues/1206">#1206</a>).</p>`;
  }

  // ---------- Trends ----------
  // Line chart over runs. A step i-1 -> i that is not comparable is not connected, and a
  // dashed vertical marker sits between the two runs, with the change titles on hover.
  function trendChart({ title, desc, labels, subLabels, series, markers, domain, format }) {
    const id = `chart-${++chartId}`;
    const W = 680, H = 260, left = 90, right = 60, top = 16, bottom = 50;
    const plotW = W - left - right, plotH = H - top - bottom;
    const n = labels.length;
    const x = (i) => left + (n === 1 ? plotW / 2 : (i / (n - 1)) * plotW);
    const [lo, hi] = domain;
    const y = (v) => top + plotH - ((v - lo) / (hi - lo)) * plotH;
    const ticks = [lo, (lo + hi) / 2, hi].map((v) => `<line class="axis" x1="${left}" x2="${W - right}" y1="${y(v)}" y2="${y(v)}"/><text x="${left - 6}" y="${y(v) + 4}" text-anchor="end">${esc(format(v))}</text>`).join('');
    const zero = lo < 0 && hi > 0 ? `<line class="zero" x1="${left}" x2="${W - right}" y1="${y(0)}" y2="${y(0)}"/>` : '';
    const marks = markers.map((m) => {
      const mx = (x(m.index - 1) + x(m.index)) / 2;
      return `<g class="marker" tabindex="0" aria-label="Method changed: ${esc(m.title)}"><title>Method changed: ${esc(m.title)}</title><line x1="${mx}" x2="${mx}" y1="${top}" y2="${top + plotH}"/><text x="${mx}" y="${top - 4}" text-anchor="middle">method changed</text></g>`;
    }).join('');
    let lines = '';
    for (const s of series) {
      let seg = [];
      const flush = () => { if (seg.length > 1) lines += `<polyline class="ln ${s.cls}" fill="none" points="${seg.join(' ')}"/>`; seg = []; };
      s.values.forEach((v, i) => {
        if (i > 0 && s.breaks?.[i - 1]) flush();
        if (v == null) { flush(); return; }
        seg.push(`${x(i).toFixed(1)},${y(v).toFixed(1)}`);
        lines += `<circle class="pt ${s.cls}" cx="${x(i).toFixed(1)}" cy="${y(v).toFixed(1)}" r="4"><title>${esc(labels[i])}, ${esc(s.name)}: ${esc(format(v))}${s.n?.[i] ? `, ${esc(s.n[i])}` : ''}</title></circle>`;
      });
      flush();
    }
    const xl = labels.map((l, i) => `<text x="${x(i)}" y="${H - bottom + 18}" text-anchor="middle">${esc(l)}</text><text class="sub" x="${x(i)}" y="${H - bottom + 34}" text-anchor="middle">${esc(subLabels[i] ?? '')}</text>`).join('');
    const legend = series.map((s) => `<span class="${s.cls}">${esc(s.name)}</span>`).join('');
    return `<figure class="chart"><figcaption id="${id}-t">${esc(title)}</figcaption>
      <svg viewBox="0 0 ${W} ${H}" width="100%" role="img" aria-labelledby="${id}-t ${id}-d"><desc id="${id}-d">${esc(desc)}</desc>${ticks}${zero}${marks}${lines}${xl}</svg>
      <div class="legend" aria-hidden="true">${legend}</div></figure>`;
  }

  const TREND_METRICS = { qualityRate: 'User-facing quality', practicesRate: 'Modern WinUI practices', packagingRate: 'Packaged app', reqRate: 'Requirements met', passRate: 'Pass rate' };

  function renderTrends() {
    const T = D.trends?.[state.series]?.apps;
    const seriesOpts = [['release', 'Releases'], ['dev', 'Development runs']].map(([k, v]) => `<option value="${k}"${k === state.series ? ' selected' : ''}>${v}</option>`).join('');
    const pts = T?.points ?? [];
    const models = [...new Set(pts.flatMap((p) => p.info.models))];
    if (!models.includes(state.trendModel)) state.trendModel = models[0] ?? '';
    const modelOpts = models.map((m) => `<option value="${esc(m)}"${m === state.trendModel ? ' selected' : ''}>${esc(modelLabel(m))}</option>`).join('');
    const metricOpts = Object.entries(TREND_METRICS).map(([k, v]) => `<option value="${k}"${k === state.trendMetric ? ' selected' : ''}>${v}</option>`).join('');
    const controls = `<div class="inline-control"><label for="trend-series">Show</label><select id="trend-series">${seriesOpts}</select>
      <label for="trend-model">Model</label><select id="trend-model">${modelOpts}</select></div>`;
    const head = `<h2>Trends</h2>${controls}`;
    const excludedNote = T?.qualityExcludedChecks?.length
      ? `<p class="muted">User-facing quality here leaves out ${T.qualityExcludedChecks.map((c) => `<code>${esc(c.toUpperCase())}</code>`).join(', ')}, which earlier runs rarely measured, so every run is compared on the checks they all measured. Other tabs include them.</p>`
      : '';
    if (pts.length < 2) {
      const msg = pts.length === 0
        ? (state.series === 'release' ? 'No releases are published yet. The release trend uses releases only, never development runs.' : 'No development runs yet.')
        : 'One run so far; trends appear after the next run.';
      return `${head}<p class="verdict-sm">${msg}</p>${runInfoTable(pts)}${methodChangeList(T)}`;
    }

    const m = state.trendModel;
    const pick = (o) => o.byModel?.[m] ?? {};
    const labels = pts.map((p) => p.name);
    const nText = (p) => {
      const o = pick(p.arms[BASE] ?? { all: {}, byModel: {} }), w = pick(p.arms[WITH] ?? { all: {}, byModel: {} });
      return `n ${o.valid ?? 0} · ${w.valid ?? 0}`;
    };
    const subLabels = pts.map(nText);
    const markers = T.steps.map((s, i) => ({ s, index: i + 1 })).filter(({ s }) => Object.values(s.comparable).some((c) => c === false))
      .map(({ s, index }) => ({ index, title: s.changes.map((c) => c.title).join('; ') }));

    const gapVals = (k) => pts.map((p) => pick(p.gap)[k] ?? null);
    const gq = gapVals('qualityRate'), gr = gapVals('reqRate');
    const all = [...gq, ...gr].filter((v) => v != null);
    const lo = Math.min(0, ...all) - 0.05, hi = Math.max(0, ...all) + 0.05;
    const gapBreaks = T.steps.map((s) => !s.comparable.gap);
    const gapChart = trendChart({
      title: `Gap: ${armLabel(WITH)} minus ${armLabel(BASE)}`,
      desc: 'Percentage-point difference per run for user-facing quality and requirements met. The line is broken where the method changed.',
      labels, subLabels, markers, domain: [lo, hi], format: (v) => `${v > 0 ? '+' : ''}${Math.round(v * 100)} pts`,
      series: [
        { name: 'User-facing quality', cls: 'gq', values: gq, breaks: gapBreaks, n: subLabels },
        { name: 'Requirements met', cls: 'gr', values: gr, breaks: gapBreaks, n: subLabels },
      ],
    });

    const k = state.trendMetric;
    const armList = [BASE, CLI, WITH].filter((a) => pts.some((p) => p.arms[a]));
    const rawChart = trendChart({
      title: `${TREND_METRICS[k]}, each setup`,
      desc: `${TREND_METRICS[k]} per run for each setup. A setup's line is broken where the method changed for that setup.`,
      labels, subLabels: pts.map(() => ''), markers, domain: [0, 1], format: pctText,
      series: armList.map((a) => ({
        name: armLabel(a), cls: `s-${armClass(a)}`, breaks: T.steps.map((s) => s.comparable[a] === false),
        values: pts.map((p) => (p.arms[a] ? pick(p.arms[a])[k] ?? null : null)),
        n: pts.map((p) => (p.arms[a] ? `n ${pick(p.arms[a]).valid ?? 0} of ${pick(p.arms[a]).total ?? 0}` : '')),
      })),
    });

    const notes = T.notes.filter((nt) => nt.model === m).map((nt) => `<div class="callout warn"><p><strong>${esc(armLabel(BASE))} moved on ${esc(modelLabel(nt.model))}: something other than the skills changed (model, machine or harness).</strong> Between ${esc(nameOf(T, nt.from))} and ${esc(nameOf(T, nt.to))}: ${nt.moved.map((x) => `${esc(TREND_METRICS[x.metric])} ${pctText(x.from)} → ${pctText(x.to)}`).join(', ')}.</p></div>`).join('');

    return `${head}
      ${excludedNote}
      ${notes}
      ${gapChart}
      <div class="inline-control"><label for="trend-metric">Setups</label><select id="trend-metric">${metricOpts}</select></div>
      ${rawChart}
      ${decayTable(T)}
      ${runInfoTable(pts)}
      ${methodChangeList(T)}`;
  }

  const nameOf = (T, id) => T.points.find((p) => p.id === id)?.name ?? id;

  function decayTable(T) {
    const rowsFor = T.decay.filter((d) => d.model === state.trendModel);
    if (!rowsFor.length) return '';
    const head = `<tr><th scope="col" class="text">App</th>${T.points.map((p) => `<th scope="col">${esc(p.name)}</th>`).join('')}<th scope="col" class="text">Flag</th></tr>`;
    const body = rowsFor.map((d) => `<tr><th scope="row" class="text">${esc(d.scenario)}</th>${d.values.map((v) => (v ? `<td title="Pass rate ${pctText(v.passRate ?? 0)}, ${v.valid} valid of ${v.total}">${pct(v[d.metric])} <span class="ci">pass ${pct(v.passRate)}</span></td>` : `<td>${NA}</td>`)).join('')}<td class="text">${d.rising ? '<span class="tag">Getting easier</span>' : ''}</td></tr>`).join('');
    return `<h3>${esc(armLabel(BASE))}, per app, on ${esc(modelLabel(state.trendModel))}</h3>
      <p class="muted">User-facing quality with ${esc(armLabel(BASE))}. "Getting easier" means it rose more than ${Math.round((D.rules.appShift ?? D.rules.controlShift) * 100)} points across comparable runs, so models may be solving the app without help.</p>
      ${table(`${esc(armLabel(BASE))} user-facing quality per app and run`, head, body)}`;
  }

  function runInfoTable(pts) {
    if (!pts.length) return '';
    const commits = (list) => list.map((c) => `<a href="${REPO}/commit/${esc(c)}"><code>${esc(c.slice(0, 8))}</code></a>`).join(', ') || NA;
    const body = pts.map((p) => `<tr><th scope="row" class="text">${esc(p.name)}</th><td class="text">${esc(p.firstStartedAt?.slice(0, 10) ?? '')} to ${esc(p.lastStartedAt?.slice(0, 10) ?? '')}</td><td class="text">${commits(p.info.commits)}</td><td class="text">${p.info.pluginsCommits.length ? commits(p.info.pluginsCommits) : '<span class="muted">not recorded</span>'}</td><td class="text">${p.info.winappVersions.length ? p.info.winappVersions.map(esc).join(', ') : '<span class="muted">not recorded</span>'}</td><td class="text">${p.info.models.map(modelLabel).map(esc).join(', ')}</td><td class="text">${p.info.scoringVersions.map(esc).join(', ')}</td></tr>`).join('');
    const head = '<tr><th scope="col" class="text">Run</th><th scope="col" class="text">Dates</th><th scope="col" class="text">Commit</th><th scope="col" class="text">Plugins commit</th><th scope="col" class="text">winapp version</th><th scope="col" class="text">Models</th><th scope="col" class="text">Scoring version</th></tr>';
    return `<details class="more"><summary>Run info</summary>${table('What each run measured (apps)', head, body)}</details>`;
  }

  function methodChangeList(T) {
    const list = D.methodChanges ?? [];
    if (!list.length) return '';
    const comp = (c) => (c.comparable && typeof c.comparable === 'object'
      ? Object.entries(c.comparable).map(([a, v]) => `${esc(armLabel(a))}: ${v ? 'comparable' : 'not comparable'}`).join(', ')
      : c.comparable ? 'comparable' : 'not comparable');
    const auto = (T?.steps ?? []).flatMap((s) => s.changes).filter((c) => !list.some((x) => x.id === c.id));
    const items = [...list, ...auto].map((c) => `<li><strong>${esc(c.date)} ${esc(c.title)}</strong> (${esc((c.affects ?? []).join(', ') || 'all')}; ${c.comparable === undefined ? 'not comparable' : comp(c)}). ${esc(c.detail ?? '')}</li>`).join('');
    return `<details class="more"><summary>Method changes</summary><ul>${items}</ul></details>`;
  }

  // ---------- Details ----------
  function outcomesSection(r) {
    let html = '<h3>Outcomes</h3>';
    for (const [name, full] of Object.entries(r.benchmarks)) {
      const b = view(full);
      if (!b.arms.length) continue;
      const outs = b.outcomeNames.filter((o) => b.arms.some((a) => b.headline[a].all.outcomes[o]));
      const cols = [...outs.map((o) => ({ h: `<code title="${esc(OUTCOME_INFO[o] ?? '')}">${esc(o)}</code>`, cell: (m) => m.outcomes[o] ?? 0 })), { h: 'Total', cell: (m) => m.total }, { h: 'Credits spent', cell: (m) => num(m.creditsSpent, 0) }];
      html += table(`<code>${esc(name)}</code> outcomes by setup and model`, armModelHead(cols), armModelRows(b, b.headline, cols));
      if (b.dotnetTargets) html += `<p class="muted">.NET target: ${esc(b.dotnetTargets)}</p>`;
      if (b.notValid.length) {
        const trialLink = (n) => (r.release && r.release !== 'dev' && n.file ? `<a href="${esc(`${D.rawDataUrl}/releases/${encodeURIComponent(r.release)}/${n.file.split('/').map(encodeURIComponent).join('/')}`)}" title="This run's result file">${n.trial}</a>` : n.trial);
        const rows = b.notValid.map((n) => `<tr><th scope="row" class="text">${esc(n.scenario)}</th><td class="text">${esc(armLabel(n.arm))}</td><td class="text">${esc(modelLabel(n.model))}</td><td>${trialLink(n)}</td><td class="text"><code>${esc(n.outcome)}</code></td><td class="text">${n.error ? esc(n.error) : '<span class="muted">None recorded</span>'}</td><td class="text">${esc(n.dotnetTarget ?? '—')}</td><td>${num(n.credits)}</td></tr>`).join('');
        html += `<details class="more"><summary>${b.notValid.length} <code>${esc(name)}</code> run(s) that are not valid</summary>${table(`Runs that are not valid`, '<tr><th scope="col" class="text">Scenario</th><th scope="col" class="text">Setup</th><th scope="col" class="text">Model</th><th scope="col">Run</th><th scope="col" class="text">Outcome</th><th scope="col" class="text">Error</th><th scope="col" class="text">.NET target</th><th scope="col">Credits</th></tr>', rows)}</details>`;
      }
      if (name === 'apps' && b.launchLevelNames.length) {
        const lv = b.launchLevelNames;
        const lcols = lv.map((l) => ({ h: l === 'not measured' ? 'Not measured' : `Level ${esc(l)}`, cell: (m) => m.launchLevels[l] ?? 0 }));
        if (b.notMeasuredNames?.length) {
          const ncols = b.notMeasuredNames.map((id) => ({ h: esc(id.toUpperCase()), cell: (m) => m.notMeasuredChecks[id] ?? 0 }));
          html += `<details class="more"><summary>Checks that couldn't be measured</summary><p>Runs where a required check couldn't be measured because of what the agent built, such as an installer that can't be installed without someone clicking through it. These runs don't count as working apps.</p>${table('Runs with a check not measured, by setup and model', armModelHead(ncols), armModelRows(b, b.headline, ncols))}</details>`;
        }
        html += `<details class="more"><summary>How far the apps launched</summary><p>0 did not run, 1 a window exists, 2 controls respond to input, 3 the scenario's main screen appeared. "Not measured": the app ran but level 2 could not be checked.</p>${table('Launch level by setup and model (all runs)', armModelHead(lcols), armModelRows(b, b.headline, lcols))}</details>`;
      }
    }
    return html;
  }

  function tasksSection(r) {
    const b = view(r.benchmarks.tasks);
    if (!b || !b.arms.length) return '<h3>Tasks</h3><p>This release has no <code>tasks</code> runs.</p>';
    const sanity = b.sanityScenarios;
    const note = sanity.length
      ? `<p><strong>Tasks don't separate the setups yet:</strong> ${sanity.length} of ${b.scenarios.length} tasks pass in ${Math.round(D.rules.sanityPassRate * 100)}% or more of runs even with ${esc(armLabel(BASE))} (<a href="${REPO}/issues/1253">#1253</a>).</p>`
      : '';
    const excl = (arm, m) => b.headlineExcludingSanity[arm].byModel[m.byModelKey];
    let body = '';
    for (const arm of b.arms) {
      const rows = b.models.map((m) => [m, b.headline[arm].byModel[m]]);
      rows.forEach(([m, v], i) => {
        const armCell = i === 0 ? `<th scope="rowgroup" rowspan="${rows.length}" class="text">${armHtml(arm)}</th>` : '';
        const x = excl(arm, { byModelKey: m });
        body += `<tr>${armCell}<th scope="row" class="text">${esc(modelLabel(m))}</th><td>${v.valid} of ${v.total}</td><td>${frac(v.passed, v.valid)}</td><td>${pct(v.passRate)}${ci(v)}</td><td>${x.valid ? `${pct(x.passRate)} <span class="ci">${x.passed}/${x.valid}</span>` : NA}</td><td>${v.askedBeforeAdmin}</td><td>${num(v.creditsMean)}</td><td>${num(v.minutesMean, 2)}</td></tr>`;
      });
    }
    const head = `<tr><th scope="col" class="text">Setup</th><th scope="col" class="text">Model</th><th scope="col">Valid of total</th><th scope="col">Passed</th><th scope="col">Pass rate, all tasks</th><th scope="col">Pass rate without sanity checks</th><th scope="col">Asked before admin</th><th scope="col">Credits per run</th><th scope="col">Minutes per run</th></tr>`;
    const eff = hasBoth(b)
      ? `<p>Change ${esc(armLabel(WITH))} minus ${esc(armLabel(BASE))}, per model:</p><ul>${b.models.map((m) => `<li>${esc(modelLabel(m))}: pass rate ${changeHtml(b.effect.byModel[m]?.passRate)} on all tasks, ${changeHtml(b.effectExcludingSanity.byModel[m]?.passRate)} without sanity checks; credits per run ${diffNum(b.effect.byModel[m]?.creditsMean)}</li>`).join('')}</ul>`
      : '';
    return `<h3>Tasks</h3>
      <p>Small scripted jobs (packaging, signing, UI) in Windows Sandbox, ${b.scenarios.length} tasks.</p>
      ${note}${eff}
      ${table('Tasks results by setup and model', head, body)}
      <details class="more"><summary>Per task</summary>
        ${perModelMatrix(b, (v) => (v.valid ? `<span title="${v.passed} of ${v.valid}">${pct(v.passRate)}</span>` : NA), 'Pass rate by task, setup and model', 'Task', 'Sanity check, not in headline')}
      </details>`;
  }

  function commandsSection(r) {
    const benches = Object.entries(r.benchmarks).map(([bn, b]) => [bn, view(b)]);
    const cols = benches.flatMap(([bn, b]) => b.arms.map((a) => ({ bn, b, a })));
    const names = new Set();
    for (const c of cols) Object.keys(c.b.winappCommands[c.a].names).forEach((n) => names.add(n));
    if (!names.size) return '';
    const total = (n) => cols.reduce((s, c) => s + (c.b.winappCommands[c.a].names[n]?.trials ?? 0), 0);
    const sorted = [...names].sort((x, y) => total(y) - total(x) || x.localeCompare(y));
    const head = `<tr><th scope="col" rowspan="2" class="text">Command</th>${benches.map(([bn, b]) => `<th scope="colgroup" colspan="${b.arms.length}"><code>${esc(bn)}</code></th>`).join('')}</tr><tr>${cols.map((c) => `<th scope="col">${armHtml(c.a)}</th>`).join('')}</tr>`;
    const body = sorted.map((n) => `<tr><th scope="row" class="text"><code>${esc(n)}</code></th>${cols.map((c) => {
      const u = c.b.winappCommands[c.a];
      if (!u.recorded) return '<td><span class="muted">not recorded</span></td>';
      return `<td>${u.names[n]?.trials ?? 0} of ${u.recorded}</td>`;
    }).join('')}</tr>`).join('');
    return `<h3>winapp commands</h3><details class="more"><summary>Which winapp commands the agent ran, in how many runs</summary>${table('winapp commands by benchmark and setup', head, body)}</details>`;
  }

  function methodSection(r) {
    const commitLinks = (list) => list.map((c) => `<a href="${REPO}/commit/${esc(c)}"><code>${esc(c.slice(0, 8))}</code></a>`).join(', ') || NA;
    const benches = Object.entries(r.benchmarks);
    const day = (iso) => esc(iso?.slice(0, 10) ?? 'n/a');
    // One block per benchmark, so an entry that merges runs from different commits shows each.
    const perBench = benches.map(([n, b]) => `<dt><code>${esc(n)}</code></dt><dd>${b.trialCount} runs, ${day(b.firstStartedAt)} to ${day(b.lastStartedAt)}. Commit${b.commits.length === 1 ? '' : 's'}: ${commitLinks(b.commits)}. winapp version: ${b.winappVersions.length ? b.winappVersions.map(esc).join(', ') : 'not recorded'}. Scoring version: ${b.scoringVersions.map(esc).join(', ')}.</dd>`).join('');
    const rawUrl = `${D.rawDataUrl}/releases/${encodeURIComponent(r.release ?? '')}`;
    const warnings = D.warnings.length
      ? `<details><summary>${D.warnings.length} data note(s) from the build</summary><ul>${D.warnings.map((w) => `<li>${esc(w)}</li>`).join('')}</ul></details>`
      : '<p>The build found no problems in the data files.</p>';
    return `<h3>How we measured</h3>
      <dl class="facts">
        <dt>Run</dt><dd>${esc(entryName(r))}${r.label ? ` <span class="muted">(release value${r.releases.length === 1 ? '' : 's'}: ${r.releases.map(esc).join(', ')})</span>` : ''}</dd>
        <dt>Models</dt><dd>${r.models.map(modelLabel).map(esc).join(', ')}</dd>
        ${perBench}
      </dl>
      <ul>
        <li>Three setups: ${[BASE, CLI, WITH].map((a) => `<strong>${esc(armLabel(a))}</strong> (<code>${esc(a)}</code>): ${esc(ARM_INFO[a].desc)}`).join(' ')} Each "change" is ${esc(armLabel(WITH))} minus ${esc(armLabel(BASE))}. The Skills tab shows only ${esc(armLabel(WITH))}, because the other setups have no skills installed.</li>
        <li>In the <code>apps</code> benchmark an agent builds a complete WinUI app from a written brief. Each run is one agent attempt at one scenario, with one model and one setup.</li>
        <li>${esc(DEFS.valid)}</li>
        <li>${esc(DEFS.works)}</li>
        <li>${esc(DEFS.quality)}</li>
        <li>${esc(DEFS.practices)}</li>
        <li>${esc(DEFS.requirements)}</li>
        <li>${esc(DEFS.pass)} Pass rates show a 95% confidence interval (Wilson).</li>
        <li>${esc(DEFS.design)}</li>
        <li>${esc(DEFS.credits)} No dollar prices are used.</li>
      <li>${esc(DEFS.working)}</li>
        <li>A scenario passed in ${Math.round(D.rules.sanityPassRate * 100)}% or more of valid runs with ${esc(armLabel(BASE))} is a sanity check: it can't show whether the tools help (<a href="${REPO}/issues/1253">#1253</a>). Sanity-check tasks are left out of the tasks headline; apps scenarios are flagged but kept.</li>
        <li>Flags: a model is flagged when its pass rate on a setup differs from the other models' by ${Math.round(D.rules.modelSplitPoints * 100)} points or more, or when it uses more than ${D.rules.costMultiple}x the credits it used on the other setups. Flags point to where to look; they are not results.</li>
        <li>A skill is labeled only when it has at least ${D?.rules?.minScenariosForClaim ?? 10} scenarios that passed calibration (each checker passes its good solution and fails its broken ones, and the scenario has headroom). Every other skill shows "Not measured yet", with how many it has.</li>
        <li>${esc(DEFS.claim)} App builds need at least ${D?.rules?.minAppsForLabel ?? 12} apps for any label but "Not enough evidence yet". The noise floor is ${Math.round((D?.rules?.noiseFloor ?? 0.03) * 100)} points until an A/A run measures one. Cost is shown per model with its 95% range but not labeled yet: there is no noise floor for cost until that run. Development runs get the same labels, marked provisional.</li>
        <li>Each app counts once: its change is the average of its models' changes, so the same app on three models isn't counted as three tests. Every percentage on this page belongs to one model; models are never added together into one number.</li>
        <li>p comes from a sign-flip test that uses the size of each app's change, not only how many apps won or lost; with up to 20 apps it is computed exactly. Won, tied and lost (a change under half a point is a tie) are shown beside it. p is corrected with Holm's method across the headline measures, and with Benjamini-Hochberg across skills.</li>
        <li>The 95% range beside a change comes from resampling apps 5,000 times.</li>
      </ul>
      <p>Raw run files: ${!r.release || r.release === 'dev'
        ? 'development (<code>dev</code>) runs are not published.'
        : `<a href="${esc(rawUrl)}">${esc(rawUrl)}</a> (works once the <code>benchmark-data</code> branch exists).`} Format: <a href="${REPO}/blob/main/benchmarks/RESULTS-FORMAT.md">RESULTS-FORMAT.md</a>. Every number on this page: <a href="data.json">data.json</a>. To rerun: <a href="${REPO}/blob/main/benchmarks/apps/README.md">apps</a>, <a href="${REPO}/blob/main/benchmarks/tasks/README.md">tasks</a>.</p>
      ${warnings}`;
  }

  function renderDetails(r) {
    return `<h2>Details</h2>${outcomesSection(r)}${tasksSection(r)}${commandsSection(r)}${methodSection(r)}`;
  }

  // ---------- cost ----------
  const ratioText = (x) => (x == null ? NA : `${x.toFixed(2)}×`);
  function costTable(name, b) {
    const unit = name === 'apps' ? 'app' : 'run';
    const head = `<tr><th scope="col" class="text">Model</th>${b.arms.map((a) => `<th scope="col">${armHtml(a)}</th>`).join('')}<th scope="col">${esc(armLabel(WITH))} ÷ ${esc(armLabel(BASE))}</th></tr>`;
    const cell = (v) => {
      if (!v?.valid) return `<td>${NA}</td>`;
      const tokTitle = `Mean tokens per ${unit}: input ${Math.round(v.inputTokensMean ?? 0).toLocaleString('en-US')}, output ${Math.round(v.outputTokensMean ?? 0).toLocaleString('en-US')}, cache read ${Math.round(v.cacheReadTokensMean ?? 0).toLocaleString('en-US')}; ${v.valid} valid runs`;
      return `<td><span title="${esc(tokTitle)}">${num(v.creditsMean, 1)}</span><span class="ci">${big(v.inputTokensMean)} in · ${big(v.outputTokensMean)} out</span></td>`;
    };
    const rows = b.models.map((m) => [m, (a) => b.headline[a].byModel[m], b.costRatio?.byModel[m]]);
    const body = rows.map(([m, get, ratio]) => `<tr><th scope="row" class="text">${esc(modelLabel(m))}</th>${b.arms.map((a) => cell(get(a))).join('')}<td>${ratioText(ratio)}</td></tr>`).join('');
    return `<h3><code>${esc(name)}</code></h3>${table(`Mean credits per ${unit} (valid runs), with mean input and output tokens per ${unit}`, head, body)}${workingTable(name, b)}`;
  }

  function workingTable(name, b) {
    const head = `<tr><th scope="col" class="text">Model</th>${b.arms.map((a) => `<th scope="col">${armHtml(a)}</th>`).join('')}</tr>`;
    const cell = (v) => {
      if (!v?.attempts) return `<td>${NA}</td>`;
      const val = v.creditsPerWorking == null ? '<span class="muted">none worked</span>' : num(v.creditsPerWorking, 1);
      return `<td>${val}<span class="ci">${v.working} of ${v.attempts} worked</span></td>`;
    };
    const rows = b.models.map((m) => [m, (a) => b.headline[a].byModel[m]]);
    const body = rows.map(([m, get]) => `<tr><th scope="row" class="text">${esc(modelLabel(m))}</th>${b.arms.map((a) => cell(get(a))).join('')}</tr>`).join('');
    return table(`${tip('Credits per working app', 'working')} (<code>${esc(name)}</code>)`, head, body);
  }

  function renderCost(r) {
    const parts = ['apps', 'tasks'].filter((n) => r.benchmarks[n]).map((n) => costTable(n, r.benchmarks[n]));
    if (!parts.length) return '<h2>Cost</h2><p>No runs in this entry.</p>';
    const bottom = ['apps', 'tasks'].filter((n) => r.benchmarks[n]?.costBottomLine?.length)
      .map((n) => `<p><strong><code>${esc(n)}</code>:</strong></p><ul>${r.benchmarks[n].costBottomLine.map((s) => `<li>${esc(s)}</li>`).join('')}</ul>`).join('');
    const bottomBlock = bottom ? `<div class="callout"><h3>Bottom line</h3>${bottom}<p class="muted">${esc(D.rules.costCaveat ?? '')}</p></div>` : '';
    return `<h2>Cost</h2>${bottomBlock}${parts.join('')}
      <p class="muted">Credits already reflect each model's price (1 credit = 1,000,000,000 nano-AIU); tokens don't, so don't compare tokens across models. Hover a credit value for cache-read tokens.</p>`;
  }

  // ---------- page ----------
  const TRACK_NAMES = { apps: 'App builds', tasks: 'Skill scenarios', 'skill-loading': 'Skill loading' };
  // Measurement health first: per track, what ran, what failed for reasons that aren't the agent's, whether the
  // run tested the release it is shown as, and one trust verdict.
  function renderHealth(r) {
    const h = r.health;
    if (!h) return '';
    const limit = D.rules.maxHarnessErrorShare ?? 0.02;
    const rows = Object.entries(h.tracks).map(([bn, t]) => {
      const facts = [
        `<li><strong>${t.valid}</strong> valid of ${t.measured} trials</li>`,
        t.leftOut
          ? `<li>${t.leftOut.na + t.leftOut.timedOut} left out (${t.leftOut.na} n/a, ${t.leftOut.timedOut} timed out), not counted in routing</li>`
          : `<li>${t.agentFailures} agent failure${t.agentFailures === 1 ? '' : 's'} <span class="muted">(the agent's own failures, such as a failed build or a timeout: they count against the setup)</span></li>`,
        `<li class="${t.harnessShare > limit ? 'bad' : ''}">${t.harnessErrors} harness error${t.harnessErrors === 1 ? '' : 's'} <span class="muted">(${pctText(t.harnessShare)}; the limit is ${pctText(limit)}; left out of results)</span></li>`,
        `<li>${t.planned == null ? '<span class="muted">No plan: missing trials can’t be counted</span>' : `${t.missing} of ${t.planned} planned trials missing`}</li>`,
        t.noiseCopies ? `<li>${t.noiseCopies} noise cop${t.noiseCopies === 1 ? 'y' : 'ies'}${t.noiseCopiesNotValid ? `, ${t.noiseCopiesNotValid} not valid` : ''} <span class="muted">(never in results)</span></li>` : '',
        t.retried ? `<li>${t.retried} retried</li>` : '',
        `<li class="fresh ${t.freshness.state}">${esc(t.freshness.text)}${t.freshness.ageDays != null ? ` <span class="muted">Last trial ${t.freshness.ageDays} day${t.freshness.ageDays === 1 ? '' : 's'} before this page was built.</span>` : ''}</li>`,
      ].join('');
      return `<div class="health-track ${t.verdict.level}"><p class="health-verdict"><span class="dot" aria-hidden="true"></span><strong>${esc(TRACK_NAMES[bn] ?? bn)}</strong> ${esc(t.verdict.text)}</p><ul class="health-facts">${facts}</ul></div>`;
    }).join('');
    return `<h2 id="health-title" class="health-title">Measurement health</h2>${rows}`;
  }
  const current = () => D.releases.find((x) => x.id === state.release) ?? D.releases[0];
  const entryName = (r) => r.label ?? (r.id === 'dev' ? 'dev (development runs)' : r.id);

  function render() {
    const r = current();
    state.release = r.id;
    $('release-meta').textContent = `${r.firstStartedAt?.slice(0, 10) ?? ''} to ${r.lastStartedAt?.slice(0, 10) ?? ''}`;
    $('banner').innerHTML = r.releases.includes('dev')
      ? '<p class="banner">Development runs, not a release. Numbers may change.</p>'
      : '';
    $('health').innerHTML = renderHealth(r);
    $('panel-overview').innerHTML = renderOverview(r);
    $('panel-apps').innerHTML = renderApps(r);
    $('panel-skills').innerHTML = renderSkills(r);
    $('panel-cost').innerHTML = renderCost(r);
    $('panel-details').innerHTML = renderDetails(r);
    drawTrends();
    $('footer').innerHTML = `Built ${esc(D.generatedAt.slice(0, 16).replace('T', ' '))} UTC. All numbers: <a href="data.json">data.json</a>.`;
    bindAppMetric();
  }

  // Trends depend on all runs, not the selected one. Its selectors are redrawn with the panel.
  function drawTrends() {
    $('panel-trends').innerHTML = renderTrends();
    for (const [id, key] of [['trend-series', 'series'], ['trend-model', 'trendModel'], ['trend-metric', 'trendMetric']]) {
      const sel = $(id);
      if (!sel) continue;
      sel.addEventListener('change', () => { state[key] = sel.value; drawTrends(); $(id)?.focus(); });
    }
  }

  // The selector is redrawn with its panel, so bind it after each draw.
  function bindAppMetric() {
    const sel = $('app-metric');
    if (!sel) return;
    sel.addEventListener('change', () => {
      state.appMetric = sel.value;
      $('panel-apps').innerHTML = renderApps(current());
      bindAppMetric();
      $('app-metric').focus();
    });
  }

  function selectTab(name, focus) {
    const tabs = [...document.querySelectorAll('[role="tab"]')];
    if (!tabs.some((t) => t.dataset.tab === name)) name = 'overview';
    state.tab = name;
    for (const t of tabs) {
      const on = t.dataset.tab === name;
      t.setAttribute('aria-selected', String(on));
      t.tabIndex = on ? 0 : -1;
      $(t.getAttribute('aria-controls')).hidden = !on;
      if (on && focus) t.focus();
    }
  }

  function updateHash() {
    history.replaceState(null, '', `#${new URLSearchParams({ release: state.release, tab: state.tab })}`);
  }

  function init() {
    if (!D || !D.releases?.length) {
      $('main').innerHTML = '<p>No benchmark data was found. Build the site with <code>build.mjs --data &lt;folder&gt;</code>.</p>';
      return;
    }
    const params = new URLSearchParams(location.hash.slice(1));
    // Entries arrive with releases newest-first (followed by dev runs), so the first one is the default.
    state.release = D.releases.some((r) => r.id === params.get('release')) ? params.get('release') : D.releases[0].id;
    const sel = $('release');
    sel.innerHTML = D.releases.map((r) => `<option value="${esc(r.id)}">${esc(entryName(r))}</option>`).join('');
    sel.value = state.release;
    sel.addEventListener('change', () => { state.release = sel.value; render(); updateHash(); });

    const tabs = [...document.querySelectorAll('[role="tab"]')];
    tabs.forEach((t, i) => {
      t.addEventListener('click', () => { selectTab(t.dataset.tab); updateHash(); });
      t.addEventListener('keydown', (e) => {
        const j = { ArrowRight: (i + 1) % tabs.length, ArrowLeft: (i - 1 + tabs.length) % tabs.length, Home: 0, End: tabs.length - 1 }[e.key];
        if (j === undefined) return;
        e.preventDefault();
        selectTab(tabs[j].dataset.tab, true);
        updateHash();
      });
    });
    render();
    selectTab(params.get('tab') ?? 'overview');
  }

  init();
})();
