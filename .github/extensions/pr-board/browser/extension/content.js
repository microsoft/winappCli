// PR board on GitHub pages (v2). Adds to github.com, for repos the local PR board shows:
// - the PR list: one extra line per PR (who has the review, its state, the next step) and a "Needs you" filter;
// - the PR page: an "Agent review" box at the top of Conversation, and Review / Architecture / Agent tabs after
//   Files changed (the tab is in the URL, ?board=review, so the back button works).
// Everything renders into GitHub's own page with GitHub's own Primer variables, so it follows light and dark.
// Data comes from the local board through the service worker; nothing here talks to GitHub's API.
(() => {
  if (window.__prbV2) return;
  window.__prbV2 = true;

  const IC = globalThis.PRB_ICONS || {};
  const ic = (n, size = 16, cls = "octicon") => (IC[n] || "").replace(/width="16" height="16"/, `width="${size}" height="${size}"`).replace("<svg ", `<svg class="${cls}" `);
  const esc = (s) => String(s ?? "").replace(/[&<>"']/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));
  const av = (login, s = 20) => login ? `<img class="avatar" src="https://github.com/${encodeURIComponent(login)}.png?size=${s * 2}" width="${s}" height="${s}" alt="@${esc(login)}" loading="lazy">` : "";
  const rel = (iso) => { if (!iso) return ""; const m = Math.round((Date.now() - Date.parse(iso)) / 60000); return m < 1 ? "just now" : m < 60 ? `${m} min ago` : m < 1440 ? `${Math.round(m / 60)} h ago` : `${Math.round(m / 1440)} d ago`; };
  const plural = (n, one, many = `${one}s`) => `${n} ${n === 1 ? one : many}`;
  const api = (method, path, body) => new Promise((resolve) => {
    try { chrome.runtime.sendMessage({ api: { method, path, body } }, (r) => resolve(r || { ok: false, data: { error: chrome.runtime.lastError?.message || "The extension didn't answer." } })); }
    catch (e) { resolve({ ok: false, data: { error: "The extension was reloaded. Refresh this page." } }); }
  });

  // Tiny Markdown: paragraphs, bullet lists, **bold**, `code` and https links. Everything else is text.
  const inline = (s) => esc(s).replace(/`([^`]+)`/g, "<code>$1</code>").replace(/\*\*([^*]+)\*\*/g, "<b>$1</b>")
    .replace(/\[([^\]]+)\]\((https:\/\/[^)\s]+)\)/g, '<a href="$2" target="_blank" rel="noopener">$1</a>');
  function md(text) {
    const out = [];
    for (const block of String(text || "").replace(/\r/g, "").split(/\n{2,}/)) {
      const lines = block.split("\n");
      if (lines.every((l) => /^\s*[-*] /.test(l) || !l.trim())) {
        out.push(`<ul>${lines.filter((l) => l.trim()).map((l) => `<li>${inline(l.replace(/^\s*[-*] /, ""))}</li>`).join("")}</ul>`);
      } else out.push(`<p>${lines.map(inline).join("<br>")}</p>`);
    }
    return `<div class="md">${out.join("")}</div>`;
  }

  // ---- Where we are ---------------------------------------------------------------------------------------
  function where() {
    const m = location.pathname.match(/^\/([^/]+)\/([^/]+)\/(pulls|pull\/(\d+))(?:\/([^/]+))?\/?$/);
    if (!m) return null;
    const repo = `${m[1]}/${m[2]}`;
    if (m[3] === "pulls") return { page: "list", repo };
    const tab = new URLSearchParams(location.search).get("board");
    return { page: "pr", repo, n: Number(m[4]), sub: m[5] || "", tab: ["review", "architecture", "agent"].includes(tab) ? tab : null };
  }
  const prUrl = (repo, n, tab) => `/${repo}/pull/${n}${tab ? `?board=${tab}` : ""}`;

  // ---- PR list ------------------------------------------------------------------------------------------
  let list = { repo: null, data: null, at: 0 };
  let filter = sessionStorage.getItem("prb-filter") || "all";
  const KIND = { you: "prb-Label--attention", work: "prb-Label--accent", wait: "", open: "" };

  function stateCell(r) {
    const dot = r.kind === "work" ? `<span class="pulse" style="color:var(--fgColor-accent)"></span>` : "";
    return `<span class="prb-Label ${KIND[r.kind] || ""} prb-state">${dot}${esc(r.stateText)}</span>`;
  }
  function agentLine(r, repo) {
    if (!r.claim) {
      return `<span class="co">${ic("copilot")}</span>${stateCell(r)}<span class="next">${esc(r.next)}</span>${r.canClaim ? `<a class="btn btn-sm" data-prb="link" href="${prUrl(repo, r.n)}">Claim review</a>` : ""}`;
    }
    const c = r.claim;
    return `<span class="who">${av(c.by, 16)} <b>${c.you ? "You" : esc(c.by)}</b>${c.machine ? ` reviewing on ${esc(c.machine)}` : " has the review"}</span><span class="sep">·</span>${stateCell(r)}<span class="next ${r.kind === "you" ? "mine" : ""}">${esc(r.next)}</span>`;
  }
  function segBar(d) {
    const b = (id, label, count, mark) => `<button type="button" data-prb="filter" data-filter="${id}" aria-pressed="${filter === id}">${mark ? `<span class="agent-mark">${ic("copilot")}</span>` : ""}${label}${count != null ? ` <span class="Counter">${count}</span>` : ""}</button>`;
    return `<div class="seg" role="group" aria-label="Agent review filter">${b("all", "All")}${b("you", "Needs you", d.counts.you, true)}${b("work", "Agent working", d.counts.work)}${b("open", "Not claimed", d.counts.open)}</div>
      ${filter !== "all" ? `<span class="hint">Showing this page's PRs only</span>` : ""}`;
  }
  async function loadList(repo, force) {
    if (!force && list.repo === repo && Date.now() - list.at < 15000) return ensureList();
    const r = await api("GET", `/api/v2/list?repo=${encodeURIComponent(repo)}`);
    list = { repo, at: Date.now(), data: r.ok ? r.data : null };
    ensureList();
  }
  function setHtml(el, html) { if (el.dataset.k !== html) { el.innerHTML = html; el.dataset.k = html; } }
  function ensureList() {
    const w = where();
    if (!w || w.page !== "list" || !list.data || list.repo !== w.repo) return;
    const d = list.data;
    const container = document.querySelector('[id$="-list-view-container"]');
    if (!container) return;
    let bar = document.getElementById("prb-seg");
    if (!bar || bar.nextElementSibling !== container) {
      bar?.remove();
      bar = Object.assign(document.createElement("div"), { id: "prb-seg", className: "prb seg-bar" });
      container.parentElement.insertBefore(bar, container);
    }
    setHtml(bar, segBar(d));
    const rows = new Map(d.rows.map((r) => [r.n, r]));
    for (const li of container.querySelectorAll('li[id*="list-view-node"]')) {
      const a = li.querySelector('a[data-testid="listitem-title-link"], h3 a[href*="/pull/"]');
      const n = Number((a?.getAttribute("href") || "").match(/\/pull\/(\d+)/)?.[1]);
      const r = rows.get(n);
      let line = li.querySelector(".prb.agent-line");
      if (!r) { line?.remove(); li.classList.toggle("prb-hidden", filter !== "all"); continue; }
      const host = li.querySelector('[class*="description__"]')?.parentElement;
      if (!host) continue;
      if (!line || line.parentElement !== host) { line?.remove(); line = Object.assign(document.createElement("div"), { className: "prb agent-line" }); host.appendChild(line); }
      setHtml(line, agentLine(r, d.repo));
      li.classList.toggle("prb-hidden", filter !== "all" && r.kind !== filter);
    }
  }

  // ---- PR page ------------------------------------------------------------------------------------------
  let item = { key: null, data: null, error: null, closed: false, at: 0 };
  const ui = { collapsed: {}, open: {}, node: null, diagram: 0, busy: null, err: null, to: "self", draft: "" };
  try { ui.collapsed = JSON.parse(localStorage.getItem("prb-collapsed") || "{}"); } catch { ui.collapsed = {}; }

  async function loadItem(repo, n, force) {
    const key = `${repo}#${n}`;
    if (!force && item.key === key && Date.now() - item.at < 4000) return ensurePr();
    const r = await api("GET", `/api/v2/item?repo=${encodeURIComponent(repo)}&n=${n}`);
    const now = where();
    if (!now || now.page !== "pr" || `${now.repo}#${now.n}` !== key) return;
    if (item.key !== key) { ui.open = {}; ui.node = null; ui.diagram = 0; ui.err = null; ui.draft = ""; }
    item = { key, at: Date.now(), data: r.ok ? r.data : null, error: r.ok ? null : r.data?.error || "The board didn't answer.", status: r.status, closed: !!r.closed && (r.repos || []).some((x) => x.toLowerCase() === repo.toLowerCase()) };
    ensurePr();
  }

  const STEP_COLOR = { you: "var(--fgColor-attention)", work: "var(--fgColor-accent)", wait: "var(--fgColor-muted)", open: "var(--fgColor-muted)" };
  function steps(v) {
    return `<ol class="prb-steps" style="--cur:${STEP_COLOR[v.kind] || STEP_COLOR.wait}" aria-label="Where this PR is">${v.steps.map((s, i) =>
      `<li class="${i < v.step ? "done" : i === v.step ? "cur" : ""}"${i === v.step ? ' aria-current="step"' : ""}><span>${esc(s)}</span></li>`).join("")}</ol>`;
  }
  function headLabel(v) {
    if (!v.claimed) return `<span class="prb-Label">Not claimed</span>`;
    if (v.kind === "you") return `<span class="prb-Label prb-Label--attention">Your move</span>`;
    return `<span class="prb-Label ${KIND[v.kind] || ""} prb-state">${v.kind === "work" ? `<span class="pulse" style="color:var(--fgColor-accent)"></span>` : ""}${esc(v.stateText)}</span>`;
  }
  function claimMenu(d) {
    const open = ui.open.__menu;
    const ms = d.machines || [];
    return `<div class="menu-wrap"><button class="btn btn-primary btn-sm" data-prb="menu" aria-haspopup="menu" aria-expanded="${!!open}" ${ui.busy ? "disabled" : ""}>${ui.busy === "claim" ? "Claiming…" : "Claim review"} ${ic("triangle-down")}</button>
      <div class="menu" role="menu" ${open ? "" : "hidden"}>
        <div class="mh">Run the review on</div>
        ${ms.map((m) => `<button role="menuitem" data-prb="claim" data-machine="${esc(m.name)}" ${m.here ? "" : "disabled"}>${ic("device-desktop")}<span>${esc(m.name)} <span class="md">${m.here ? `This machine · ${m.claimed ? `${plural(m.claimed, "review")} running` : "idle"}` : "Claim it from that machine's board"}</span></span></button>`).join("")}
        <hr>
        <button role="menuitem" disabled>${ic("sync")}<span>Least busy machine <span class="md">Coming later</span></span></button>
      </div></div>`;
  }
  function calloutAction(d) {
    const v = d.view, a = v.callout?.action;
    if (a === "claim") return v.canClaim !== false ? claimMenu(d) : "";
    if (a === "watch") return `<button class="btn btn-sm" data-prb="tab" data-tab="agent">Watch progress</button>`;
    if (a === "review") return `<button class="btn btn-sm btn-primary" data-prb="tab" data-tab="review">Review findings</button>`;
    if (a === "agent") return `<button class="btn btn-sm" data-prb="tab" data-tab="agent">Open log</button>`;
    if (a === "approve") return `<a class="btn btn-sm btn-primary" href="/${d.repo}/pull/${v.number}/files">Review changes</a>`;
    return "";
  }
  function authorAgentOf(d) {
    return (d.sessions || []).find((s) => s.role === "author" && s.id !== d.agent?.session?.id) || null;
  }
  function agentReviewBox(d, w) {
    if (!d) {
      if (item.closed) return `<div class="ar-head"><span class="ttl">${ic("copilot")} Agent review</span></div><div class="ar-body"><div class="prb-move neutral"><div class="txt"><b>Your PR board isn't running</b><span>Open the PR board in the GitHub Copilot app, then reload this page.</span></div></div></div>`;
      return "";
    }
    const v = d.view;
    const collapsed = !!ui.collapsed[`${w.repo}#${w.n}`] && v.claimed;
    const tone = { attention: "", info: "info", neutral: "neutral" }[v.callout?.tone] ?? "neutral";
    const move = v.callout ? `<div class="prb-move ${tone}"><div class="txt"><b>${esc(v.callout.title)}</b><span>${esc(v.callout.text)}</span></div>${calloutAction(d)}</div>` : "";
    let who = "";
    if (v.claimed && v.mine) {
      const aa = authorAgentOf(d);
      const state = d.agent?.busy || d.agent?.status === "running" ? "working" : "idle";
      who = `<div class="who-row"><span class="ag">${av(d.viewer, 16)} <b>You</b> reviewing on ${esc(v.claim.machine)} · ${state}</span>
        ${aa ? `<span class="ag">${av(aa.user, 16)} <b>${esc(aa.user)}'s agent</b> on ${esc(aa.machine)} · ${esc(aa.state || "")}</span>` : ""}
        <span class="spacer"></span>
        <button class="btn btn-sm btn-invisible" data-prb="tab" data-tab="agent">${ic("comment")}Message</button>
        <button class="btn btn-sm btn-invisible muted-btn" data-prb="release" ${ui.busy ? "disabled" : ""}>${ui.busy === "release" ? "Releasing…" : "Release"}</button></div>`;
    } else if (v.claimed && v.claim) {
      who = `<div class="who-row"><span class="ag">${av(v.claim.by, 16)} <b>${esc(v.claim.by)}</b>${v.claim.machine ? ` reviewing on ${esc(v.claim.machine)}` : " has the review"}</span></div>`;
    }
    const sum = collapsed ? `· ${esc(v.next)}` : "";
    return `<div class="ar-head"><span class="ttl">${ic("copilot")} Agent review</span>${headLabel(v)}<span class="sum">${sum}</span><span class="spacer"></span>
      ${v.claimed ? `<button class="btn btn-sm btn-invisible muted-btn" data-prb="collapse" aria-expanded="${!collapsed}" aria-label="${collapsed ? "Expand" : "Collapse"}">${ic(collapsed ? "unfold" : "fold")}</button>` : ""}</div>
      <div class="ar-body">${v.claimed && v.step >= 0 ? steps(v) : ""}${move}${who}${ui.err ? `<div class="err" role="alert">${esc(ui.err)}</div>` : ""}</div>`;
  }

  // Review tab
  const VERDICT = { approve: "Approve", "approve-with-comments": "Approve with comments", "needs-discussion": "Needs discussion", "request-changes": "Request changes" };
  const RISK = { low: ["prb-Label--success", "Low risk"], medium: ["prb-Label--attention", "Medium risk"], high: ["prb-Label--danger", "High risk"] };
  function sevLabel(f) {
    const cls = ["critical", "high"].includes(f.severity) ? "prb-Label--danger" : f.severity === "medium" ? "prb-Label--severe" : "";
    return `<span class="prb-Label ${cls}">${esc(f.severity || f.category)}${f.blocking ? " · blocking" : ""}</span>`;
  }
  function findingHtml(d, f) {
    const v = d.view, dec = f.decision, open = !!ui.open[f.id];
    const loc = (f.files || [])[0];
    let acts = "";
    if (f.status === "fixed") acts = `<span class="outcome sent">${ic("check-circle-fill")} Fixed in the PR</span>`;
    else if (dec?.d === "address") acts = `<span class="outcome sent">${ic("check-circle-fill")} Sent to ${esc(dec.to || "the author's agent")}</span>${v.mine ? `<button class="btn btn-sm btn-invisible muted-btn" data-prb="decide" data-id="${esc(f.id)}" data-v="undo">Undo</button>` : ""}`;
    else if (dec?.d === "skip") acts = `<span class="outcome">${ic("skip")} Skipped by you</span>${v.mine ? `<button class="btn btn-sm btn-invisible muted-btn" data-prb="decide" data-id="${esc(f.id)}" data-v="undo">Undo</button>` : ""}`;
    else if (v.mine) acts = ui.busy === `f:${f.id}` ? `<span class="outcome">Sending…</span>` : `<button class="btn btn-sm" data-prb="decide" data-id="${esc(f.id)}" data-v="address" ${ui.busy ? "disabled" : ""}>Address</button><button class="btn btn-sm" data-prb="decide" data-id="${esc(f.id)}" data-v="skip" ${ui.busy ? "disabled" : ""}>Skip</button><button class="btn btn-sm btn-invisible" data-prb="ask" data-id="${esc(f.id)}" aria-label="Ask your agent about this">${ic("comment")}</button>`;
    return `<article class="Box prb-finding ${dec || f.status === "fixed" ? "decided" : ""} ${f.status === "fixed" ? "fixed" : ""}" id="prb-${esc(f.id)}">
      <div class="fh">${sevLabel(f)}
        <div class="ft"><button class="toggle-body" data-prb="open" data-id="${esc(f.id)}" aria-expanded="${open}"><b>${inline(f.title)}</b></button>
          ${loc ? `<span class="loc mono muted">${esc(loc.path)}${loc.line ? `:${loc.line}` : ""}</span>` : ""}</div>
        <div class="acts">${acts}</div></div>
      ${open ? `<dl class="fb">${f.description ? `<dt>What's wrong</dt><dd>${md(f.description)}</dd>` : ""}${f.recommendation ? `<dt>The ask</dt><dd>${md(f.recommendation)}</dd>` : ""}
        ${(f.files || []).length ? `<dt>Files</dt><dd>${f.files.map((x) => `<div class="mono">${x.url ? `<a href="${esc(x.url)}">${esc(x.path)}${x.line ? `:${x.line}` : ""}</a>` : `${esc(x.path)}${x.line ? `:${x.line}` : ""}`}</div>`).join("")}</dd>` : ""}</dl>` : ""}
    </article>`;
  }
  function reviewTab(d) {
    const r = d.review;
    if (!r) return `<div class="Box summary"><b>The review isn't ready yet.</b><div class="muted">It appears here when the agent finishes pr-review.</div></div>`;
    const v = d.view;
    const list = r.findings || [];
    const toDecide = list.filter((f) => f.status !== "fixed" && !f.decision).length;
    const risk = RISK[r.risk];
    return `<section class="Box">
      <div class="summary"><div class="verdict"><h2>${esc(VERDICT[r.verdict] || "Review")}</h2>${risk ? `<span class="prb-Label ${risk[0]}">${risk[1]}</span>` : ""}</div>
        ${md(r.summary)}
        <div class="by">${av(d.viewer, 16)} ${v.mine ? `Your agent on ${esc(v.claim.machine)}` : "The board's agent"}${r.headSha ? ` · commit <span class="mono">${esc(r.headSha.slice(0, 7))}</span>` : ""}${r.reviewedAt ? ` · ${rel(r.reviewedAt)}` : ""}${d.reviewCommentUrl ? ` · <a href="${esc(d.reviewCommentUrl)}" target="_blank" rel="noopener">${ic("link-external")} Same review on GitHub</a>` : ""}</div></div>
      ${r.eli5 ? `<details class="fold"><summary><span class="chev">${ic("chevron-right")}</span> Explain it simply <span class="hint">for anyone new to this code</span></summary><div class="inner">${md(r.eli5)}</div></details>` : ""}
      ${r.whatChanged || (r.components || []).length ? `<details class="fold"><summary><span class="chev">${ic("chevron-right")}</span> What changed <span class="hint">${r.components.length ? plural(r.components.length, "area") : "since you last looked"}</span></summary><div class="inner">
        ${r.whatChanged ? md(r.whatChanged) : ""}${r.components.length ? `<ul>${r.components.map((c) => `<li><b>${esc(c.name)}</b>${c.role ? `: ${esc(c.role)}` : ""}</li>`).join("")}</ul>` : ""}</div></details>` : ""}
    </section>
    <div class="find-head"><h2>Findings</h2><span class="Counter">${list.length}</span><span class="spacer"></span><span class="muted" style="font-size:12px">${list.length ? toDecide ? `${toDecide} to decide` : "All decided" : "Nothing to fix"}</span></div>
    ${list.map((f) => findingHtml(d, f)).join("")}
    <p class="note">Address sends the finding to the author's agent through the private mailbox. Skip records your decision. Nothing is posted on the PR. ${d.reviewCommentUrl ? `Teammates without the extension decide the same findings by ticking boxes in <a href="${esc(d.reviewCommentUrl)}" target="_blank" rel="noopener">the review on the tracking issue</a>.` : ""}</p>
    ${ui.err ? `<div class="err" role="alert">${esc(ui.err)}</div>` : ""}`;
  }

  // Architecture tab: the review's diagram as a row of boxes in call order; click a box for its files and findings.
  function order(dg) {
    const ids = dg.nodes.map((n) => n.id), indeg = new Map(ids.map((i) => [i, 0]));
    for (const e of dg.edges) if (indeg.has(e.to)) indeg.set(e.to, indeg.get(e.to) + 1);
    const out = [], seen = new Set(), queue = ids.filter((i) => !indeg.get(i));
    while (queue.length) { const i = queue.shift(); if (seen.has(i)) continue; seen.add(i); out.push(i); for (const e of dg.edges) if (e.from === i && indeg.has(e.to)) { indeg.set(e.to, indeg.get(e.to) - 1); if (!indeg.get(e.to)) queue.push(e.to); } }
    for (const i of ids) if (!seen.has(i)) out.push(i);
    return out.map((i) => dg.nodes.find((n) => n.id === i));
  }
  function architectureTab(d) {
    const dgs = d.review?.diagrams || [];
    if (!dgs.length) return `<div class="Box summary"><b>No architecture diagram yet.</b><div class="muted">It appears here when the review includes one.</div></div>`;
    const dg = dgs[Math.min(ui.diagram, dgs.length - 1)];
    const nodes = order(dg);
    const sel = nodes.find((n) => n.id === ui.node) || nodes[0];
    const findingsOn = (n) => (d.review.findings || []).filter((f) => f.status !== "fixed" && (f.diagramRefs || []).some((r) => r.diagram === dg.id && r.node === n.id));
    const linked = (a, b) => dg.edges.some((e) => (e.from === a.id && e.to === b.id) || (e.from === b.id && e.to === a.id));
    const cls = (n) => n.kind === "external" || n.status === "external" ? "ext" : n.status === "added" ? "new" : n.status === "modified" || n.status === "removed" ? "changed" : "";
    const name = (id) => esc(dg.nodes.find((n) => n.id === id)?.label || id);
    const outs = dg.edges.filter((e) => e.from === sel.id), ins = dg.edges.filter((e) => e.to === sel.id);
    const fs = findingsOn(sel);
    return `${dgs.length > 1 ? `<div class="diag-pick" style="margin-bottom:12px">${dgs.map((x, i) => `<button class="btn btn-sm" data-prb="diagram" data-i="${i}" aria-pressed="${x === dg}">${esc(x.title)}</button>`).join("")}</div>` : ""}
    <section class="Box"><div class="Box-header"><b>${esc(dg.title || "How it fits together")}</b><span class="muted" style="font-size:12px">Click a box to see its files</span></div>
      ${dg.description ? `<div style="padding:12px 16px 0">${md(dg.description)}</div>` : ""}
      <div class="arch"><div class="prb-flow">${nodes.map((n, i) => `${i ? linked(nodes[i - 1], n) ? `<span class="prb-arrow">${ic("arrow-right")}</span>` : `<span class="gap"></span>` : ""}
        <button class="prb-node ${cls(n)}" data-prb="node" data-id="${esc(n.id)}" aria-pressed="${n === sel}"><span class="nn">${esc(n.label)}</span>${n.sublabel ? `<span class="nd">${esc(n.sublabel)}</span>` : ""}
        ${findingsOn(n).length ? `<span class="prb-Label prb-Label--severe ns">${plural(findingsOn(n).length, "finding")}</span>` : ""}</button>`).join("")}</div></div>
      <div class="prb-legend"><span><i class="new"></i>New</span><span><i class="changed"></i>Changed</span><span><i></i>Unchanged</span><span><i class="ext"></i>Outside this repo</span></div>
      <div class="nodeinfo"><b>${esc(sel.label)}</b>${sel.sublabel ? ` <span class="muted">· ${esc(sel.sublabel)}</span>` : ""}
        ${sel.description ? md(sel.description) : ""}
        ${(sel.files || []).length ? `<ul>${sel.files.map((f) => `<li class="mono">${f.url ? `<a href="${esc(f.url)}">${esc(f.path)}</a>` : esc(f.path)}${f.note ? ` <span class="muted">${esc(f.note)}</span>` : ""}</li>`).join("")}</ul>` : ""}
        ${outs.length ? `<div class="muted" style="font-size:12px;margin-top:6px">Calls ${outs.map((e) => `${name(e.to)}${e.label ? ` (${esc(e.label)})` : ""}`).join(", ")}</div>` : ""}
        ${ins.length ? `<div class="muted" style="font-size:12px">Used by ${ins.map((e) => name(e.from)).join(", ")}</div>` : ""}
        ${fs.map((f) => `<div style="margin-top:6px"><a href="#" data-prb="see-finding" data-id="${esc(f.id)}">See "${inline(f.title)}"</a></div>`).join("")}</div>
    </section>`;
  }

  // Agent tab: who's working on it, what happened, and a composer.
  function agentTab(d, w) {
    const v = d.view;
    const rows = (d.sessions || []).map((s) => {
      const working = /^running/.test(s.state || "");
      return `<div class="srow">${av(s.user, 32)}<div class="sd"><b>${s.role === "author" ? "Author agent" : s.role === "reviewer" ? "Reviewer agent" : "Agent"}</b> · ${s.user === d.viewer ? "You" : esc(s.user)}
        <div class="sm"><span>${ic("device-desktop")} ${esc(s.machine)}</span>${s.name ? `<span>${esc(s.name)}</span>` : ""}<span>${esc(s.state || "")}</span><span>checked in ${rel(s.checkin)}</span></div></div>
        ${working ? `<span class="prb-Label prb-Label--accent prb-state"><span class="pulse" style="color:var(--fgColor-accent)"></span>Working</span>` : `<span class="prb-Label">${esc((s.state || "idle").split(":")[0])}</span>`}</div>`;
    });
    if (!rows.length && d.agent?.session) rows.push(`<div class="srow">${av(d.viewer, 32)}<div class="sd"><b>Reviewer agent</b> · You<div class="sm"><span>${ic("device-desktop")} ${esc(d.machine)}</span>${d.agent.session.name ? `<span>${esc(d.agent.session.name)}</span>` : ""}<span>${esc(d.agent.outcome || "")}</span></div></div>
      ${d.agent.busy || d.agent.status === "running" ? `<span class="prb-Label prb-Label--accent prb-state"><span class="pulse" style="color:var(--fgColor-accent)"></span>Working</span>` : `<span class="prb-Label">Idle</span>`}</div>`);
    if (!rows.length) rows.push(`<div class="srow"><div class="sd muted">${d.agent?.status === "running" ? esc(d.agent.outcome || "Starting the review…") : "No agent session yet."}</div></div>`);
    const items = [
      ...(d.log || []).map((x) => ({ ...x, at: x.at })),
      ...(d.messages || []).map((m) => ({ kind: m.kind === "reply" ? "reply" : "mail", ...m })),
    ].sort((a, b) => String(a.at).localeCompare(String(b.at))).slice(-40);
    // Events sit on a timeline line; messages are comment bubbles between them.
    const parts = items.map((x) => {
      if (x.kind === "event") return `<div class="tl-item"><span class="badge">${ic(/claimed|released/i.test(x.text) ? "person" : /GitHub:/.test(x.text) ? "sync" : "copilot")}</span><span>${esc(x.text)}</span><span class="when">${rel(x.at)}</span></div>`;
      if (x.kind === "mail") return `<div class="tl-item"><span class="badge">${ic("comment")}</span><span><b>@${esc(x.who)}</b> messaged ${esc(x.to)}: ${esc(String(x.text).slice(0, 160))}${x.delivered ? ` <span class="muted">${ic("check")} delivered</span>` : ""}</span><span class="when">${rel(x.at)}</span></div>`;
      if (x.kind === "reply" || x.role === "agent") return `<div class="prb-comment agent"><div>${av(d.viewer, 40)}</div><div class="bubble"><div class="h">${ic("copilot")} <b>${esc(x.from || x.who || "Your agent")}</b> replied <span class="when">${rel(x.at)}</span></div><div class="b">${md(x.text)}</div></div></div>`;
      if (x.role === "user") return `<div class="prb-comment mine"><div>${av(d.viewer, 40)}</div><div class="bubble"><div class="h"><b>You</b>${x.from ? ` <span>${esc(x.from)}</span>` : ""} <span class="when">${rel(x.at)}</span></div><div class="b">${md(x.text)}</div></div></div>`;
      return `<div class="tl-item"><span class="badge">${ic("info")}</span><span>${esc(String(x.text).slice(0, 300))}</span><span class="when">${rel(x.at)}</span></div>`;
    });
    const log = [];
    for (const h of parts) {
      if (h.startsWith('<div class="tl-item">') && log.length && log[log.length - 1].tl) log[log.length - 1].html += h;
      else log.push({ tl: h.startsWith('<div class="tl-item">'), html: h });
    }
    const logHtml = log.map((g) => (g.tl ? `<div class="tl">${g.html}</div>` : g.html)).join("");
    const aa = authorAgentOf(d);
    const canSelf = v.claimed && v.mine;
    const to = canSelf ? ui.to : "author";
    return `<section class="Box sessions" aria-label="Sessions working on this PR"><div class="Box-header"><b>Working on this PR</b>${d.trackingUrl ? `<span class="spacer"></span><a style="font-size:12px" href="${esc(d.trackingUrl)}">Tracking issue</a>` : ""}</div>${rows.join("")}</section>
      ${logHtml}
      <form class="Box composer" data-prb="compose">
        <div class="ch">To <select data-prb="to" aria-label="Send to">
          ${canSelf ? `<option value="self" ${to === "self" ? "selected" : ""}>Your reviewer agent · ${esc(v.claim.machine)}</option>` : ""}
          <option value="author" ${to === "author" ? "selected" : ""}>${aa ? `${esc(aa.user)}'s author agent · ${esc(aa.machine)}` : `${esc(v.author)}'s agent (their board)`}</option></select>
          <span>${to === "author" ? "Goes to their private mailbox, marked as from you." : ""}</span></div>
        <label class="sr" for="prb-msg">Message</label>
        <textarea id="prb-msg" placeholder="Ask a question or give direction…">${esc(ui.draft)}</textarea>
        <div class="cf"><span>${ic("info")} ${d.trackingUrl ? `Posted on <a href="${esc(d.trackingUrl)}" target="_blank" rel="noopener">the tracking issue</a>; a comment there works the same` : "Stays on this machine"}</span><span class="spacer"></span><button class="btn btn-primary btn-sm" type="submit" ${ui.busy === "send" ? "disabled" : ""}>${ui.busy === "send" ? "Sending…" : "Send"}</button></div>
      </form>${ui.err ? `<div class="err" role="alert">${esc(ui.err)}</div>` : ""}`;
  }

  // Tabs after "Files changed", in GitHub's own tab style.
  let selectedToken = null;
  function ensureTabs(d, w) {
    const nav = document.querySelector('nav[aria-label="Pull request navigation"]');
    const bar = nav?.firstElementChild;
    if (!bar) return;
    const files = bar.querySelector('a[href$="/files"], a[href$="/changes"]');
    if (!files) return;
    const anchors = [...bar.querySelectorAll("a:not(.prb-tab)")];
    for (const a of anchors) { const t = [...a.classList].find((c) => /^selected__/.test(c)); if (t) selectedToken = t; }
    const base = [...files.classList].filter((c) => !/^selected__/.test(c)).join(" ");
    const counterCls = bar.querySelector('[data-component="CounterLabel"]')?.className || "Counter";
    const v = d?.view;
    const tabs = !d ? [] : [
      ...(d.review ? [["review", "Review", "copilot", (d.review.findings || []).filter((f) => f.status !== "fixed" && !f.decision).length || null], ["architecture", "Architecture", "graph", null]] : []),
      ...(v?.claimed ? [["agent", "Agent", "comment", null]] : []),
    ];
    const html = tabs.map(([id, label, icon, count]) => `<a class="prb-tab ${base}${w.tab === id && selectedToken ? ` ${selectedToken}` : ""}" ${w.tab === id ? 'aria-current="page"' : ""} href="${prUrl(w.repo, w.n, id)}" data-prb="tab" data-tab="${id}">${ic(icon, 16, "octicon fg-muted mr-2 d-none d-sm-inline-block")}${label}${count != null ? `<span aria-hidden="true" class="${esc(counterCls)}">${count}</span>` : ""}</a>`).join("");
    let group = bar.querySelector(".prb-tabs");
    if (!tabs.length) { group?.remove(); }
    else {
      if (!group || group !== bar.lastElementChild) { group?.remove(); group = Object.assign(document.createElement("span"), { className: "prb-tabs" }); group.style.display = "contents"; bar.appendChild(group); }
      setHtml(group, `<span class="prb-tab-divider" aria-hidden="true"></span>${html}`);
    }
    // While one of our tabs is open, GitHub's own tab isn't the selected one.
    for (const a of anchors) {
      if (w.tab && selectedToken && a.classList.contains(selectedToken)) { a.classList.remove(selectedToken); a.dataset.prbWasSelected = "1"; a.removeAttribute("aria-current"); }
      else if (!w.tab && a.dataset.prbWasSelected) { delete a.dataset.prbWasSelected; a.classList.add(selectedToken); a.setAttribute("aria-current", "page"); }
    }
  }

  function ensurePr() {
    const w = where();
    if (!w || w.page !== "pr" || item.key !== `${w.repo}#${w.n}`) return;
    const d = item.data;
    if (!d && !item.closed) return cleanupPr();
    ensureTabs(d, w);
    const timeline = document.querySelector(".pull-discussion-timeline");
    const root = timeline?.closest('[class*="PageLayout-PageLayoutRoot"]');
    // The Agent review box, above the conversation.
    if (timeline) {
      let box = document.getElementById("prb-ar");
      if (!box || box.nextElementSibling !== timeline) {
        box?.remove();
        box = Object.assign(document.createElement("section"), { id: "prb-ar", className: "prb Box ar" });
        box.setAttribute("aria-label", "Agent review");
        timeline.parentElement.insertBefore(box, timeline);
      }
      box.classList.toggle("collapsed", !!ui.collapsed[`${w.repo}#${w.n}`] && !!d?.view?.claimed);
      setHtml(box, agentReviewBox(d, w));
    }
    // Our tab's page takes the place of the conversation and sidebar.
    const tab = d && w.tab && ((w.tab !== "agent" && d.review) || (w.tab === "agent" && d.view.claimed) || w.tab === "review" || w.tab === "architecture") ? w.tab : null;
    document.documentElement.classList.toggle("prb-tab-on", !!tab && !!root);
    let page = document.getElementById("prb-page");
    if (tab && root) {
      root.classList.add("prb-hide-when-tab");
      if (!page || page.previousElementSibling !== root) { page?.remove(); page = Object.assign(document.createElement("div"), { id: "prb-page", className: "prb tab-page" }); root.parentElement.insertBefore(page, root.nextSibling); }
      keepDraft();
      setHtml(page, `<div class="inner">${tab === "review" ? reviewTab(d) : tab === "architecture" ? architectureTab(d) : agentTab(d, w)}</div>`);
      restoreDraft();
    } else {
      page?.remove();
      root?.classList.remove("prb-hide-when-tab");
    }
  }
  let focused = false;
  function keepDraft() { const t = document.getElementById("prb-msg"); if (t) { ui.draft = t.value; focused = document.activeElement === t; } }
  function restoreDraft() { const t = document.getElementById("prb-msg"); if (t) { if (t.value !== ui.draft) t.value = ui.draft; if (focused) { t.focus(); t.setSelectionRange(t.value.length, t.value.length); } } }
  function cleanupPr() {
    document.getElementById("prb-ar")?.remove();
    document.getElementById("prb-page")?.remove();
    document.querySelector(".prb-tabs")?.remove();
    document.querySelector(".prb-hide-when-tab")?.classList.remove("prb-hide-when-tab");
    document.documentElement.classList.remove("prb-tab-on");
  }

  // ---- Actions --------------------------------------------------------------------------------------------
  async function post(path, body, busy) {
    const w = where();
    ui.busy = busy; ui.err = null; ensurePr();
    const r = await api("POST", path, { repo: w.repo, n: w.n, ...body });
    ui.busy = null;
    if (!r.ok) ui.err = r.data?.error || "That didn't work.";
    await loadItem(w.repo, w.n, true);
    return r;
  }
  function setTab(tab) {
    const w = where();
    if (!w || w.page !== "pr") return;
    const url = prUrl(w.repo, w.n, tab === "overview" ? null : tab);
    if (w.sub) { location.assign(url); return; } // from Files/Commits/Checks: GitHub loads Conversation, then our tab
    history.pushState({ prb: tab }, "", url);
    ui.err = null;
    ensurePr();
    window.scrollTo({ top: 0 });
  }

  // Capture phase, so GitHub's own row and tab handlers don't also act on our clicks.
  window.addEventListener("click", (e) => {
    const t = e.target.closest?.("[data-prb]");
    if (!t || !t.closest(".prb, .prb-tabs")) { if (ui.open.__menu && !e.target.closest?.(".menu-wrap")) { ui.open.__menu = false; ensurePr(); } return; }
    const act = t.dataset.prb, w = where();
    if (act === "link") { e.stopPropagation(); return; }
    if (act === "to" || act === "compose") return;
    e.preventDefault(); e.stopPropagation();
    if (act === "filter") { filter = t.dataset.filter; sessionStorage.setItem("prb-filter", filter); ensureList(); return; }
    if (act === "tab") return setTab(t.dataset.tab);
    if (act === "menu") { ui.open.__menu = !ui.open.__menu; return ensurePr(); }
    if (act === "claim") { ui.open.__menu = false; return post("/api/v2/claim", { machine: t.dataset.machine }, "claim"); }
    if (act === "release") return post("/api/v2/release", {}, "release");
    if (act === "collapse") { const k = `${w.repo}#${w.n}`; ui.collapsed[k] = !ui.collapsed[k]; localStorage.setItem("prb-collapsed", JSON.stringify(ui.collapsed)); return ensurePr(); }
    if (act === "open") { ui.open[t.dataset.id] = !ui.open[t.dataset.id]; return ensurePr(); }
    if (act === "decide") return post("/api/v2/finding", { id: t.dataset.id, decision: t.dataset.v }, `f:${t.dataset.id}`);
    if (act === "ask") { const f = item.data?.review?.findings?.find((x) => x.id === t.dataset.id); ui.draft = f ? `About "${f.title}": ` : ""; ui.to = "self"; setTab("agent"); setTimeout(() => { const m = document.getElementById("prb-msg"); if (m) { m.focus(); m.setSelectionRange(m.value.length, m.value.length); } }, 50); return; }
    if (act === "node") { ui.node = t.dataset.id; return ensurePr(); }
    if (act === "diagram") { ui.diagram = Number(t.dataset.i) || 0; ui.node = null; return ensurePr(); }
    if (act === "see-finding") { ui.open[t.dataset.id] = true; setTab("review"); setTimeout(() => document.getElementById(`prb-${t.dataset.id}`)?.scrollIntoView({ block: "center" }), 50); }
  }, true);
  window.addEventListener("change", (e) => { if (e.target.matches?.('select[data-prb="to"]')) { keepDraft(); ui.to = e.target.value; ensurePr(); } }, true);
  window.addEventListener("input", (e) => { if (e.target.id === "prb-msg") ui.draft = e.target.value; }, true);
  window.addEventListener("submit", async (e) => {
    if (!e.target.matches?.('form[data-prb="compose"]')) return;
    e.preventDefault(); e.stopPropagation();
    const text = ui.draft.trim();
    if (!text) return;
    const sel = e.target.querySelector("select");
    const r = await post("/api/v2/message", { to: sel?.value === "author" ? "author" : "self", text }, "send");
    if (r.ok) { ui.draft = ""; focused = false; ensurePr(); }
  }, true);

  // ---- Keep up with GitHub's page --------------------------------------------------------------------------
  let lastHref = null, timer = null;
  function onNavigate() {
    const w = where();
    if (!w) { cleanupPr(); return; }
    if (w.page === "list") { cleanupPr(); loadList(w.repo); }
    else { loadItem(w.repo, w.n); }
  }
  function tick() {
    if (location.href !== lastHref) { lastHref = location.href; onNavigate(); return; }
    const w = where();
    if (w?.page === "list") ensureList(); else if (w?.page === "pr") ensurePr();
  }
  new MutationObserver(() => { clearTimeout(timer); timer = setTimeout(tick, 150); }).observe(document.documentElement, { childList: true, subtree: true });
  window.addEventListener("popstate", () => setTimeout(tick, 0));
  setInterval(() => {
    if (document.visibilityState !== "visible") return;
    const w = where();
    if (w?.page === "pr") loadItem(w.repo, w.n, true);
    else if (w?.page === "list" && Date.now() - list.at > 20000) loadList(w.repo, true);
  }, 6000);
  tick();
})();
