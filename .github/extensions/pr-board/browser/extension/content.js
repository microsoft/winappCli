// Adds the PR board panel to GitHub pull request and issue pages of the repos your board shows.
// The panel is an iframe of this extension's own page (panel.html), which loads the local board. GitHub's page
// can't frame 127.0.0.1 directly, and it never sees the board's token: only panel.html asks the helper for it.
(() => {
  const BOX = "prboard-panel";
  let shown = null; // "repo#kind:n" now on screen
  let busy = false;
  const prefs = { width: 460, collapsed: false };
  chrome.storage.local.get(["width", "collapsed"], (v) => { Object.assign(prefs, v); if (document.getElementById(BOX)) layout(); });

  const parse = () => {
    const m = location.pathname.match(/^\/([^/]+)\/([^/]+)\/(pull|issues)\/(\d+)/);
    return m ? { repo: `${m[1]}/${m[2]}`, kind: m[3] === "pull" ? "pr" : "issue", n: Number(m[4]) } : null;
  };
  const theme = () => {
    const mode = document.documentElement.dataset.colorMode;
    return mode === "dark" || (mode !== "light" && matchMedia("(prefers-color-scheme: dark)").matches) ? "dark" : "light";
  };
  const clamp = (w) => Math.max(320, Math.min(Math.round(innerWidth * 0.7), w));

  function remove() {
    document.getElementById(BOX)?.remove();
    document.body.style.removeProperty("margin-right");
    shown = null;
  }
  function layout() {
    const box = document.getElementById(BOX);
    if (!box) return;
    const w = clamp(prefs.width);
    box.classList.toggle("collapsed", prefs.collapsed);
    box.style.width = prefs.collapsed ? "28px" : `${w}px`;
    document.body.style.marginRight = prefs.collapsed ? "28px" : `${w}px`;
  }
  function save() { chrome.storage.local.set({ width: prefs.width, collapsed: prefs.collapsed }); }

  function build(it, dark, note) {
    remove();
    const box = document.createElement("div");
    box.id = BOX;
    const bg = dark ? "#0d1117" : "#ffffff", border = dark ? "#3d444d" : "#d1d9e0", fg = dark ? "#e6edf3" : "#1f2328", muted = dark ? "#9198a1" : "#59636e";
    box.style.cssText = `position:fixed;right:0;top:0;bottom:0;z-index:100;background:${bg};border-left:1px solid ${border};display:flex;flex-direction:column;font:12px -apple-system,"Segoe UI",sans-serif;color:${fg}`;
    box.innerHTML = `<style>
      #${BOX} .pb-bar{display:flex;align-items:center;gap:6px;height:28px;padding:0 6px 0 10px;border-bottom:1px solid ${border};flex:none}
      #${BOX} .pb-bar b{flex:1;white-space:nowrap;overflow:hidden;text-overflow:ellipsis}
      #${BOX} button{font:inherit;color:${muted};background:transparent;border:0;border-radius:4px;padding:2px 6px;cursor:pointer}
      #${BOX} button:hover{color:${fg};background:${dark ? "#262c36" : "#eff2f5"}}
      #${BOX} iframe{flex:1;width:100%;border:0;display:block}
      #${BOX} .pb-grip{position:absolute;left:-3px;top:0;bottom:0;width:6px;cursor:ew-resize}
      #${BOX} .pb-tab{display:none;writing-mode:vertical-rl;padding:10px 0;width:28px;height:auto}
      #${BOX} .pb-note{padding:12px;color:${muted}}
      #${BOX}.collapsed .pb-bar,#${BOX}.collapsed iframe,#${BOX}.collapsed .pb-grip,#${BOX}.collapsed .pb-note{display:none}
      #${BOX}.collapsed .pb-tab{display:block}
    </style>
    <div class="pb-grip" title="Drag to resize"></div>
    <button class="pb-tab" title="Show the PR board">PR board ‹</button>
    <div class="pb-bar"><b>PR board · ${it.kind === "pr" ? "PR" : "Issue"} #${it.n}</b><button class="pb-hide" title="Hide the panel">›</button></div>`;
    if (note) box.insertAdjacentHTML("beforeend", `<div class="pb-note"></div>`), (box.querySelector(".pb-note").textContent = note);
    else {
      const fr = document.createElement("iframe");
      fr.id = "prboard-frame";
      fr.title = "PR board";
      fr.allow = "clipboard-write";
      fr.src = chrome.runtime.getURL(`panel.html?${new URLSearchParams({ repo: it.repo, kind: it.kind, item: String(it.n), theme: dark ? "dark" : "light" })}`);
      box.appendChild(fr);
    }
    box.querySelector(".pb-hide").onclick = () => { prefs.collapsed = true; save(); layout(); };
    box.querySelector(".pb-tab").onclick = () => { prefs.collapsed = false; save(); layout(); };
    box.querySelector(".pb-grip").onpointerdown = (e) => {
      e.preventDefault();
      const fr = box.querySelector("iframe");
      if (fr) fr.style.pointerEvents = "none";
      const move = (ev) => { prefs.width = clamp(innerWidth - ev.clientX); layout(); };
      const up = () => { removeEventListener("pointermove", move); removeEventListener("pointerup", up); if (fr) fr.style.pointerEvents = ""; save(); };
      addEventListener("pointermove", move);
      addEventListener("pointerup", up);
    };
    document.body.appendChild(box);
    layout();
  }

  // GitHub navigates without reloading the page, so check the address every second.
  async function sync() {
    const it = parse();
    const key = it ? `${it.repo}#${it.kind}:${it.n}:${theme()}` : null;
    if (key === shown || busy) return;
    if (!it) return remove();
    busy = true;
    try {
      const st = await chrome.runtime.sendMessage({ get: "status" }).catch((e) => ({ ok: false, error: e.message }));
      const ours = (st?.repos || []).some((r) => r.toLowerCase() === it.repo.toLowerCase());
      if (!ours) { remove(); shown = key; return; }
      build(it, theme() === "dark", st.ok ? null : `The PR board isn't running. Open the PR board in the GitHub Copilot app, then reload this page.`);
      shown = key;
    } finally { busy = false; }
  }
  setInterval(sync, 1000);
  sync();
})();
