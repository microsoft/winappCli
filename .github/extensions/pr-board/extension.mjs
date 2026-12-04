import { readdirSync } from "node:fs";
// Extension: pr-board
// An inbox of a repo's pull requests with a per-PR workspace: status, timeline,
// draft review, review/post/merge buttons, and a thread with the hosting agent.
import { createServer } from "node:http";
import { readFileSync, existsSync, statSync, watchFile, unwatchFile } from "node:fs";
import { createHash, randomBytes } from "node:crypto";
import { dirname, isAbsolute, join } from "node:path";
import { fileURLToPath } from "node:url";
import { joinSession, createCanvas, CanvasError } from "@github/copilot-sdk/extension";
import { buildCards, buildIssueCards, detectRepo, computeReadiness, fetchReadinessRaw, requestCopilotReview, fetchBranchCompare, fetchChangesSince, fetchCodeRefs, fetchDetail, fetchPrFiles, fetchGitHubView, fetchIssues, fetchRepoData, fetchReviewDiff, fetchMergeInfo, mergePr, cancelMerge, fullSha, sameCommit, claState, GhError, GROUPS } from "./github.mjs";
import { addHistory, addMessage, readState, stateFile, updateItem, updateMeta, updatePr } from "./store.mjs";
import { adaptFinding, adaptReview, composeGithubReview, isBlockingFinding, GUIDE, mergeReview, normalizeReview, REVIEW_SCHEMA, withLinks } from "./review.mjs";
import { writeFileSync as writeFile, mkdirSync as mkdir } from "node:fs";
import { artifactsDir } from "./store.mjs";
import { createStreamer } from "./stream.mjs";
import * as reg from "./registry.mjs";
import { applyFields, canWriteFields, configureFields } from "./fields.mjs";
import * as v2 from "./v2.mjs";
import { homedir } from "node:os";
import { unlinkSync } from "node:fs";
import { ingestMedia, openWindow, serveMedia, startDownload, tryScript, tryStatus } from "./tryit.mjs";
import { candidates, LAYERS, normalizeSettings, plan, sampleMachine, today } from "./auto.mjs";
import { autoPrompt, mailboxPrompt, keepReadyAutoPrompt, loadReviewPrompt, trySeePrompt, rerunReviewPrompt, readyForReviewPrompt, requestReviewerPrompt, fixFindingPrompt, fixDescriptionPrompt, branchCommentsPrompt, openBranchPrPrompt, choosePrompt, fixPrompt, openPrPrompt, answerPrompt, explainerPrompt, explainPrompt, postFindingsPrompt, explainChangesPrompt, startIssuePrompt, statusUpdatePrompt, summarizeRepliesPrompt, messagePrompt, monitorPrompt, openChatPrompt, postPrompt, reviewPrompt, summarizeAllPrompt, summarizePrompt, syncPrompt } from "./prompts.mjs";

const HERE = dirname(fileURLToPath(import.meta.url));
const REPO_RE = /^[\w.-]+\/[\w.-]+$/;
const AUTO_REFRESH_MS = 120_000;
const MIN_REFRESH_GAP_MS = 15_000;
const MIN_FORCED_GAP_MS = 5_000;
const TOKEN = randomBytes(16).toString("hex");

let session;

// ---- Boards (one per repo, shared by every canvas instance) ---------------

// Saved activity goes stale: a session synced "busy" that never synced again, an agent run that never reported back,
// a question nobody answered. Past these ages the board stops calling it work in progress.
const STALE_MS = { busy: 2 * 3600e3, running: 6 * 3600e3, pending: 3 * 3600e3 };
function freshLocal(l, now = Date.now()) {
    if (!l) return l;
    const old = (iso, ms) => now - (Date.parse(iso) || 0) > ms;
    const out = { ...l };
    if (l.sync?.activity === "busy" && old(l.sync.at, STALE_MS.busy)) out.sync = { ...l.sync, activity: "unknown", staleBusySince: l.sync.at };
    if (l.agent?.status === "running" && old(l.agent.updatedAt, STALE_MS.running)) out.agent = null;
    if (l.pending && old(l.pending.at, STALE_MS.pending)) out.pending = null;
    if (l.summarizing && old(l.summarizing.at, STALE_MS.pending)) out.summarizing = null;
    if (l.explainerPending && old(l.explainerPending, STALE_MS.pending)) out.explainerPending = null;
    return out;
}
const freshAll = (map) => Object.fromEntries(Object.entries(map || {}).map(([k, v]) => [k, freshLocal(v)]));

// An issue with an open, draft or merged PR on the board is "covered": it has no row of its own. The PR is the
// item, with an "Fixes Issue #n" chip, and it carries the issue's thread, explainer, next step and session.
function mergeCovered(cards, issues) {
    const onBoard = new Set(cards.map((c) => c.number));
    const byPr = new Map();
    for (const ic of issues) {
        ic.coveredBy = (ic.prs || []).filter((p) => p.state !== "closed" && onBoard.has(p.number)).map((p) => p.number);
        ic.covered = ic.coveredBy.length > 0 || (ic.state !== "OPEN" && ic.pr?.state === "merged");
        for (const n of ic.coveredBy) (byPr.get(n) || byPr.set(n, []).get(n)).push(ic);
    }
    const merged = cards.map((c) => {
        const iss = byPr.get(c.number);
        if (!iss) return c;
        const l = { ...(c.local || {}) };
        const extra = iss.flatMap((i) => (i.local?.thread || []).map((m) => ({ ...m, issue: i.number })));
        if (extra.length) l.thread = [...(l.thread || []), ...extra].sort((a, b) => String(a.at).localeCompare(String(b.at)));
        const first = (k) => iss.map((i) => i.local?.[k]).find(Boolean);
        if (!l.explainer && first("explainer")) l.explainer = { ...first("explainer"), fromIssue: iss.find((i) => i.local?.explainer).number };
        for (const k of ["next", "session", "pending", "explainerPending"]) if (!l[k] && first(k)) l[k] = first(k);
        if (!l.sync && first("sync")) l.sync = first("sync");
        // Replies you already read on the issue stay read on the PR.
        const seen = [l.lastSeenAt, ...iss.map((i) => i.local?.lastSeenAt)].filter(Boolean).sort().at(-1);
        if (seen) l.lastSeenAt = seen;
        return { ...c, replied: c.replied || iss.map((i) => i.replied && { ...i.replied, issue: i.number }).find(Boolean) || null, issues: iss.map((i) => ({ number: i.number, title: i.title, url: i.url, state: i.state })), local: l };
    });
    return { cards: merged, issues };
}

// The last GitHub read that worked, on disk, so a failed read (or a fresh extension process) can still show the
// board and run a tick. Maps are stored as entry lists.
const snapshotFile = (repo) => join(artifactsDir(), `${repo.replace("/", "__")}.github.json`);
function saveSnapshot(repo, data) {
    try {
        mkdir(artifactsDir(), { recursive: true });
        writeFile(snapshotFile(repo), JSON.stringify({ at: Date.now(), data: { ...data, queue: [...(data.queue || new Map())], activity: [...(data.activity || new Map())] } }));
    } catch { /* best effort */ }
}
function loadSnapshot(repo) {
    try {
        const s = JSON.parse(readFileSync(snapshotFile(repo), "utf8"));
        return { at: s.at, data: { ...s.data, queue: new Map(s.data.queue), activity: new Map(s.data.activity) } };
    } catch { return null; }
}
// How old a fallback snapshot may be for a tick to still start work from it.
const STALE_TICK_MS = 30 * 60_000;
const agoText = (ms) => { const m = Math.round((Date.now() - ms) / 60_000); return m < 1 ? "just now" : m < 60 ? `${m} min ago` : `${Math.round(m / 60)} h ago`; };

class Board {
    constructor(repo) {
        this.repo = repo;
        this.data = null;
        this.dataAt = 0; // when this.data was read from GitHub
        this.error = null;
        this.fetchedAt = 0;
        this.inflight = null;
        this.clients = new Set();
        this.timer = null;
        this.watching = false;
        this.ready = new Map(); // PR number -> { key, at, raw }: GitHub data for the readiness gates
        this.readyInflight = null;
        this.headSeen = new Map(); // PR -> { sha, at }: when the board first saw its latest non-merge commit
        this.ticking = false;
        // Replies older than this never count as unread, so a new install doesn't flag every old reply.
        if (!readState(repo).meta.readBaseline) updateMeta(repo, (m) => { m.readBaseline ??= new Date().toISOString(); });
    }

    // Read GitHub again right now, even if it was read a moment ago (after you merge or queue something).
    async refreshNow() {
        if (this.inflight) await this.inflight.catch(() => {});
        this.fetchedAt = 0;
        return this.refresh({ force: true });
    }

    async refresh({ force = false } = {}) {
        if (this.inflight) return this.inflight;
        const gap = Date.now() - this.fetchedAt;
        // A negative gap means the clock went back (or a test moved it): read again rather than wait it out.
        if (this.data && gap >= 0 && gap < (force ? MIN_FORCED_GAP_MS : MIN_REFRESH_GAP_MS)) return;
        this.inflight = (async () => {
            try {
                this.data = await fetchRepoData(this.repo);
                this.dataAt = Date.now();
                saveSnapshot(this.repo, this.data);
                const st = readState(this.repo);
                // A merged PR's agent isn't working any more: clear a "running" status that never got reported back.
                for (const p of this.data.merged) {
                    if (st.prs[String(p.number)]?.agent?.status === "running") updatePr(this.repo, p.number, (s) => { s.agent = null; addHistory(s, "Cleared a leftover \"agent working\" status: the PR is merged"); });
                }
                // Remember a PR waiting on its CLA, and flag it once when the CLA turns green.
                for (const p of this.data.open) {
                    const cla = claState(p.statusCheckRollup), had = st.prs[String(p.number)]?.claPending;
                    if (cla === "unsigned" && !had) updatePr(this.repo, p.number, (s) => { if (!s.claPending) s.claPending = { at: nowIso() }; });
                    else if (cla === "signed" && had) updatePr(this.repo, p.number, (s) => { if (!s.claPending) return; s.claPending = null; s.claSignedAt = nowIso(); note(s, "CLA signed: ready for first review"); });
                }
                // Only issues someone is working on here (a linked session); assigned issues come from GitHub.
                const linked = Object.entries(st.issues).filter(([, v]) => v.session?.id).map(([k]) => Number(k));
                const prIndex = new Map([...this.data.open.map((p) => [p.number, { number: p.number, state: "OPEN", isDraft: !!p.isDraft, url: p.url }]), ...this.data.merged.map((p) => [p.number, { number: p.number, state: "MERGED", isDraft: false, url: p.url }])]);
                this.issues = await fetchIssues(this.repo, { linked, prIndex, localIssues: st.issues });
                this.error = null;
                await refreshLiveSessions();
                if (!this.refreshReadiness()) this.keepReadyTick().catch(() => {});
                // Only the session showing this board starts work on its own. Other sessions load this extension
                // too (for its tools); they must not pick up runs, or the prompts land in the wrong session.
                if (!this.noAuto && hostsBoard(this.repo)) this.autoTick().catch(() => {});
            } catch (e) {
                this.error = { code: e instanceof GhError ? e.code : "error", message: e.message };
                // GitHub didn't answer: keep showing the last good read (from this process, or from disk) and say how old it is.
                if (!["gh_auth", "gh_missing"].includes(this.error.code)) {
                    if (!this.data) { const s = loadSnapshot(this.repo); if (s) { this.data = s.data; this.dataAt = s.at; } }
                    if (this.data && this.dataAt) Object.assign(this.error, { stale: true, dataAt: new Date(this.dataAt).toISOString(), message: `GitHub didn't answer (${e.message}). Showing what the board read ${agoText(this.dataAt)}.` });
                }
            } finally {
                this.fetchedAt = Date.now();
                this.inflight = null;
                this.broadcast();
            }
        })();
        this.broadcast();
        return this.inflight;
    }

    // PRs you're responsible for getting ready: you wrote them, or a session here works on them as the author.
    lifecycleOf(p, st) {
        return p.author?.login === this.data?.viewer || st.prs[String(p.number)]?.role === "author";
    }

    // Read the readiness gates' GitHub data in the background. Re-read when the PR changes, or every two minutes
    // while a gate isn't green (CI finishing doesn't change the PR's updatedAt).
    refreshReadiness({ only = null, force = false } = {}) {
        if (this.readyInflight || !this.data) return this.readyInflight;
        const st = readState(this.repo);
        const due = this.data.open.filter((p) => (only ? p.number === only : this.lifecycleOf(p, st))).filter((p) => {
            const h = this.ready.get(p.number);
            if (force || !h || h.key !== `${p.headRefOid}|${p.updatedAt}`) return true;
            return !computeReadiness(h.raw, st.prs[String(p.number)] || {})?.allGreen && Date.now() - h.at > 2 * 60_000;
        });
        if (!due.length) return null;
        this.readyInflight = (async () => {
            for (let i = 0; i < due.length; i += 3) {
                await Promise.all(due.slice(i, i + 3).map((p) => fetchReadinessRaw(this.repo, p.number)
                    .then((raw) => this.ready.set(p.number, { key: `${p.headRefOid}|${p.updatedAt}`, at: Date.now(), raw }))
                    .catch((e) => this.ready.set(p.number, { key: null, at: Date.now(), raw: this.ready.get(p.number)?.raw || null, error: e.message }))));
            }
        })().finally(() => { this.readyInflight = null; this.broadcast(); this.keepReadyTick().catch(() => {}); });
        return this.readyInflight;
    }

    // "Keep it ready" (Agent merge on): for each new non-merge commit, request a Copilot review once, and once the
    // commit has been stable for 5 minutes, ask the agent once to rerun pr-review on it. Never when not watching.
    async keepReadyTick() {
        if (this.ticking || !this.data || !hostsBoard(this.repo)) return;
        this.ticking = true;
        try {
            const st = readState(this.repo);
            for (const p of this.data.open) {
                const local = freshLocal(st.prs[String(p.number)] || {});
                if (!local.sync?.agentMerge?.enabled || !this.lifecycleOf(p, st) || this.data.queue?.get?.(p.number)) continue;
                const raw = this.ready.get(p.number)?.raw;
                if (!raw || raw.headRefOid !== p.headRefOid) continue;
                const r = computeReadiness(raw, local, { keepReady: true });
                const sha = r.reviewHead;
                if (this.headSeen.get(p.number)?.sha !== sha) this.headSeen.set(p.number, { sha, at: Date.now() });
                if (!r.copilot.covered && !r.copilot.requested && !r.copilot.open && local.copilotAsked?.sha !== sha) {
                    const res = await requestCopilotReview(this.repo, p.number);
                    updatePr(this.repo, p.number, (s) => {
                        s.copilotAsked = { sha, at: nowIso(), ok: res.ok, how: res.how || null, error: res.error || null };
                        addHistory(s, res.ok ? `The board requested a Copilot review of ${sha.slice(0, 7)}` : `The board couldn't request a Copilot review of ${sha.slice(0, 7)}: ${res.error}`);
                    });
                    const h = this.ready.get(p.number);
                    if (h) h.key = null;
                }
                const stable = Date.now() - this.headSeen.get(p.number).at >= 5 * 60_000;
                const askedByGetReady = !!local.readyAsked && (local.readyAsked.head === p.headRefOid || local.readyAsked.sha === sha);
                // While the author session is busy it's still pushing (a keep-ready run): ask once it goes idle, for
                // whatever the head is then, instead of once per commit along the way.
                const sessionBusy = local.sync?.activity === "busy";
                if (!r.reviewCovered && local.reviewAsked?.sha !== sha && !askedByGetReady && !local.pending && !sessionBusy && stable) {
                    const card = this.card(p.number);
                    updatePr(this.repo, p.number, (s) => { s.reviewAsked = { sha, at: nowIso() }; s.pending = { id: "rereview", at: nowIso() }; note(s, `The board asked the agent to run pr-review on ${sha.slice(0, 7)}`); });
                    await send(rerunReviewPrompt(card, this.repo, sha), this.repo, p.number, { quiet: true });
                }
            }
        } finally {
            this.ticking = false;
            this.broadcast();
        }
    }

    // Proactive mode: start what's due (see auto.mjs). how: "send" prompts the hosting agent, "return" hands the
    // prompts back to the caller (pr_board_tick), "none" only plans. Runs are deduped through the state file, so
    // several sessions with the board open never start the same run twice.
    async autoTick({ how = "send" } = {}) {
        if (!this.data || this.autoBusy) return { started: [], plan: null };
        this.autoBusy = true;
        try {
            this.machine = sampleMachine();
            const snap = this.snapshot();
            const p = plan(snap, readState(this.repo).meta, { machine: this.machine });
            const started = [];
            if (how !== "none") for (const job of p.start) started.push(await this.startRun(job, snap, how));
            return { started, plan: p };
        } finally {
            this.autoBusy = false;
            this.broadcast();
        }
    }

    // Start one run: record it (timeline, today's count, the item's running run), then prompt the agent.
    async startRun(job, snap, how, by = "auto") {
        const card = [...snap.cards, ...snap.issues].find((c) => c.number === job.number && (c.kind === "issue") === (job.kind === "issue"));
        const layer = LAYERS.find((l) => l.id === job.layer);
        const heavy = job.layer !== "notice";
        const line = `Auto · ${layer.title.toLowerCase()} because ${job.reason} (layer ${layer.n})${by === "user" ? ", started by you" : ""}`;
        updateItem(this.repo, job.kind, job.number, (s) => {
            s.auto ??= {};
            s.auto.done = { ...(s.auto.done || {}), [job.key]: nowIso() };
            s.auto.lastAt = nowIso();
            s.auto.running = { key: job.key, layer: job.layer, reason: job.reason, at: nowIso() };
            if (job.layer === "keepReady") {
                // The same state as the Get it ready button, marked as turned on by the board.
                s.pending = { id: "get-ready", at: nowIso() };
                s.readyAsked = { head: card?.headSha || null, sha: card?.readiness?.reviewHead || null, at: nowIso() };
                s.monitorPending = { enable: true, actions: ["address_reviews", "fix_ci", "resolve_conflicts"], at: nowIso() };
                s.keepReadyAuto = { at: nowIso(), reason: job.reason };
            }
            note(s, line);
        });
        updateMeta(this.repo, (m) => {
            m.auto ??= {};
            if (heavy) m.auto.counts = { [today()]: ((m.auto.counts || {})[today()] || 0) + 1 };
            m.auto.log = [...(m.auto.log || []), { at: nowIso(), kind: job.kind, number: job.number, layer: job.layer, key: job.key, reason: job.reason, by }].slice(-50);
        });
        const prompt = job.layer === "keepReady" ? keepReadyAutoPrompt(card, this.repo, card?.readiness, job) : autoPrompt(job, card, this.repo);
        if (how === "send") {
            try { await session.send({ prompt }); }
            catch (e) { updateItem(this.repo, job.kind, job.number, (s) => { s.auto.running = null; note(s, `Auto · couldn't reach the agent: ${e.message}`); }); }
        }
        return { repo: this.repo, kind: job.kind, number: job.number, layer: job.layer, key: job.key, reason: job.reason, prompt };
    }
    snapshot() {
        const state = readState(this.repo);
        const local = freshAll(state.prs);
        const out = {
            repo: this.repo,
            sync: { syncedAt: state.meta.syncedAt || null, requestedAt: state.meta.syncRequestedAt || null },
            readBaseline: state.meta.readBaseline || null,
            liveSessions: liveSessions.list,
            liveSessionsNote: liveSessions.note,
            registry: reg.registryFor(this.repo),
            groups: GROUPS,
            viewer: this.data?.viewer || null,
            ...mergeCovered(this.data ? buildCards(this.data, local).map((card) => {
                const out = card.local?.review ? { ...card, local: { ...card.local, review: withLinks(card.local.review, card.url) } } : card;
                if (card.section === "merged") return out;
                const raw = this.data.open.find((p) => p.number === card.number);
                if (!raw || !this.lifecycleOf(raw, state)) return out;
                const r = this.ready.get(card.number);
                // Issues the board links to this PR, so the description check can suggest the right "Fixes #".
                const linkedIssues = Object.entries(state.issues).filter(([, v]) => v.linkedPr === card.number || (v.branch && v.branch === r?.raw?.headRefName)).map(([k]) => Number(k));
                const keepReady = !!(card.local?.sync?.agentMerge?.enabled || card.local?.monitorPending?.enable);
                return { ...out, lifecycle: true, keepReady, readiness: r?.raw ? computeReadiness(r.raw, card.local || {}, { linkedIssues, keepReady }) : null, readinessError: r?.error || null };
            }) : [], buildIssueCards((this.issues || []).filter((i) => !(i.labels || []).some((l) => l === reg.LABEL || l === reg.INDEX_LABEL)), freshAll(state.issues), this.data?.viewer || null)),
            streams: streamer.forRepo(this.repo),
            error: this.error,
            fetchedAt: this.fetchedAt ? new Date(this.fetchedAt).toISOString() : null,
            loading: !!this.inflight,
        };
        if (this.data) { const { start, ...auto } = plan(out, state.meta, { machine: this.machine }); out.auto = { ...auto, layers: LAYERS }; }
        return out;
    }

    issueCard(number) {
        return this.snapshot().issues.find((c) => c.number === number) || null;
    }

    item(kind, number) {
        return kind === "issue" ? this.issueCard(number) : this.card(number);
    }

    card(number) {
        return this.snapshot().cards.find((c) => c.number === number) || null;
    }

    broadcast() {
        if (!this.clients.size) return;
        const payload = `event: board\ndata: ${JSON.stringify(this.snapshot())}\n\n`;
        for (const res of this.clients) res.write(payload);
    }

    sendStream(update) {
        const payload = `event: stream\ndata: ${JSON.stringify(update)}\n\n`;
        for (const res of this.clients) res.write(payload);
    }

    addClient(res) {
        this.clients.add(res);
        if (!this.timer) this.timer = setInterval(() => this.refresh(), AUTO_REFRESH_MS);
        if (!this.watching) {
            // Other sessions' extension processes write the same file; follow their updates.
            watchFile(stateFile(this.repo), { interval: 1500 }, () => this.broadcast());
            this.watching = true;
        }
    }

    removeClient(res) {
        this.clients.delete(res);
        if (!this.clients.size) {
            clearInterval(this.timer);
            this.timer = null;
            if (this.watching) unwatchFile(stateFile(this.repo));
            this.watching = false;
        }
    }
}

const boards = new Map();
let knownRepo = null;
const streamer = createStreamer({
    defaultRepo: () => knownRepo,
    isPending: (repo, kind, number) => {
        const st = readState(repo);
        return !!(kind === "issue" ? st.issues : st.prs)[String(number)]?.pending;
    },
    onUpdate: (repo, update) => {
        for (const [r, b] of boards) if (r.toLowerCase() === repo.toLowerCase()) b.sendStream(update);
    },
});
function board(repo) {
    if (!boards.has(repo)) boards.set(repo, new Board(repo));
    return boards.get(repo);
}

// The full queued run (with its events) for a key, for Run now.
function candidatesFor(b, key) {
    return candidates(b.snapshot(), normalizeSettings({}, readState(b.repo).meta.auto?.settings)).find((q) => q.key === key) || null;
}

let defaultRepoPromise = null;
function defaultRepo() {
    defaultRepoPromise ??= detectRepo(process.cwd()).then((r) => (knownRepo = r));
    return defaultRepoPromise;
}

// Without repo, use the current folder's repo. A coordinator often runs outside a checkout, so fall back to
// the repo of an open board, then to the only repo with saved board state.
async function resolveRepo(repo) {
    let r = repo || (await defaultRepo());
    if (!r) r = hostedRepos()[0] || [...boards.keys()][0] || null;
    if (!r) {
        const saved = (() => { try { return readdirSync(artifactsDir()).filter((f) => /^[\w.-]+__[\w.-]+\.json$/.test(f)); } catch { return []; } })();
        if (saved.length === 1) r = saved[0].replace(/\.json$/, "").replace("__", "/");
    }
    if (!r || !REPO_RE.test(r)) throw new Error("Couldn't tell which GitHub repo to use. Pass repo as \"owner/name\".");
    return r;
}

// ---- Card actions from the UI ----------------------------------------------

const POST_EVENTS = new Set(["approve", "request_changes", "comment"]);
const nowIso = () => new Date().toISOString();

// The user acted on an item, so an explicit "your move" from the agent is done, and any snooze ends.
function userActed(s) {
    if (s.next?.owner === "you") s.next = null;
    s.snoozeUntil = null;
}
const OWNERS = ["you", "agent", "author", "reviewer", "reporter", "ci"];

// Done / Snooze / a choice from the board's "Your move" box. Shared by PRs and issues.
async function runBallAction({ repo, kind, number, action, extra, card }) {
    const upd = (fn) => (kind === "issue" ? updateItem(repo, "issue", number, fn) : updatePr(repo, number, fn));
    if (action === "ball-done") {
        upd((s) => { if (s.next?.owner === "you") s.next = null; s.ballDone = { key: String(extra.key || "").slice(0, 400), at: nowIso() }; s.snoozeUntil = null; addHistory(s, "You marked your move done"); });
    } else if (action === "ball-snooze") {
        const until = new Date(String(extra.until || ""));
        if (Number.isNaN(until.getTime()) || until.getTime() <= Date.now()) throw httpError(400, "Pick a time in the future.");
        upd((s) => { s.snoozeUntil = until.toISOString(); addHistory(s, `You snoozed it until ${until.toLocaleString()}`); });
    } else if (action === "ball-unsnooze") {
        upd((s) => { s.snoozeUntil = null; });
    } else if (action === "choose") {
        const choice = String(extra.choice || "").trim().slice(0, 300);
        if (!choice) throw httpError(400, "Pick a choice.");
        const next = (readState(repo)[kind === "issue" ? "issues" : "prs"][String(number)] || {}).next || null;
        upd((s) => { s.next = null; s.snoozeUntil = null; s.pending = { id: "choice", at: nowIso() }; addMessage(s, "user", `${next?.action ? next.action + ": " : ""}${choice}`); });
        await send(choosePrompt(card, repo, next, choice), repo, number, { quiet: true, kind });
    } else if (action === "open-pr") {
        upd((s) => { userActed(s); s.pending = { id: "open-pr", at: nowIso() }; note(s, "You asked the agent to open a PR"); });
        await send(openPrPrompt(card, repo), repo, number, { quiet: true, kind });
    } else if (action === "fix") {
        upd((s) => { userActed(s); s.pending = { id: "fix", at: nowIso() }; note(s, "You asked the agent to fix what's blocking it"); });
        await send(fixPrompt(card, repo, String(extra.what || "").slice(0, 300)), repo, number, { quiet: true, kind });
    } else return null;
    board(repo).broadcast();
    return { ok: true };
}
const BALL_ACTIONS = new Set(["ball-done", "ball-snooze", "ball-unsnooze", "choose", "open-pr", "fix"]);
// Actions that are the user acting on the item (they hand the ball to the agent or GitHub).
const ACTING = new Set(["get-ready", "request-reviewer", "fix-finding", "fix-description", "review", "post", "post-findings", "answer", "monitor", "status-update", "summarize-replies", "explain-changes", "start-issue"]);

// Record an event in both the timeline and the thread, so the thread reads as one story.
function note(s, text) {
    addHistory(s, text);
    addMessage(s, "system", text);
}

// Merge, queue or turn on auto-merge for a PR, or undo that. Only the board's Merge dialog calls this, after the
// user confirmed; there's no agent tool for it, so proactive runs can't merge. GitHub is read again first, and the
// merge is pinned to the commit the user saw, so nothing merges if the PR changed in between.
async function mergeAction(repo, pr, what, body) {
    const b = board(repo);
    let info;
    try { info = await fetchMergeInfo(repo, pr); } catch (e) { throw httpError(502, e.message); }
    if (what === "cancel") {
        if (!info.cancel) throw httpError(409, "It isn't in the merge queue and auto-merge is off.");
        try { await cancelMerge(repo, pr, { id: info.id, inQueue: !!info.inQueue, autoMerge: !!info.autoMerge }); } catch (e) { throw httpError(502, `Couldn't undo it: ${e.message}`); }
        updatePr(repo, pr, (s) => { s.merge = { state: "off", at: nowIso() }; note(s, info.inQueue ? "You took it out of the merge queue" : "You turned off auto-merge"); });
    } else {
        if (String(body.head || "") !== info.head) throw httpError(409, "New commits landed after you opened this. Look again before merging.");
        if (!info.action) throw httpError(409, info.why || "It can't merge yet.");
        if (body.op !== info.action.op || !!body.auto !== !!info.action.auto) throw httpError(409, "What merging would do has changed since you opened this. Look again.");
        let r;
        try { r = await mergePr(repo, pr, { head: info.head, op: info.action.op, auto: info.action.auto, method: info.method }); } catch (e) { throw httpError(502, e.message); }
        const state = r.already || (info.action.op === "queue" ? (info.action.auto && info.blockers.length ? "auto" : "queued") : info.action.auto ? "auto" : "merged");
        const text = {
            queued: `You added it to the merge queue for ${info.base}. GitHub merges it once the queue's checks pass.`,
            auto: info.queue ? `You turned on auto-merge. GitHub adds it to the merge queue for ${info.base} once it's approved and checks pass.` : `You turned on auto-merge. GitHub merges it into ${info.base} once it's approved and checks pass.`,
            merged: `You merged it into ${info.base}.`,
        }[state];
        updatePr(repo, pr, (s) => { s.merge = { state, at: nowIso(), head: info.head }; userActed(s); note(s, text); });
    }
    b.broadcast();
    await Promise.race([b.refreshNow(), new Promise((r) => setTimeout(r, 10000))]).catch(() => {});
    let after = null;
    try { after = await fetchMergeInfo(repo, pr); } catch { after = null; }
    return { ok: true, info: after };
}

// "Try it": the PR's CI build in a terminal. The terminal is the app's own terminal canvas, opened through the
// runtime (or by the hosting agent if the runtime won't let an extension open it), or a separate window.
const tryTerminals = new Map(); // repo#pr -> { instanceId, how, sha, at }
async function tryAction(repo, pr, op, body) {
    const b = board(repo);
    if (!b.data) await b.refresh();
    const card = b.card(pr);
    if (!card) throw httpError(404, `PR #${pr} isn't on the board.`);
    const sha = card.headSha;
    const key = `${repo}#${pr}`;
    if (op === "download") {
        const started = startDownload(repo, sha, () => b.broadcast());
        updatePr(repo, pr, (s) => note(s, `You asked for the build of ${String(sha).slice(0, 7)} to try it`));
        b.broadcast();
        return { ok: true, started };
    }
    const tryIt = card.local?.review?.tryIt || [];
    if (op === "open" || op === "window") {
        const t = await tryScript(repo, pr, sha, tryIt).catch((e) => { throw httpError(409, e.message); });
        const title = `winapp from PR #${pr}`;
        if (op === "window") {
            try { await openWindow(t, title); } catch (e) { throw httpError(500, e.message); }
            tryTerminals.set(key, { how: "window", sha, at: nowIso() });
            return { ok: true, how: "window" };
        }
        const instanceId = `pr-try-${pr}-${String(sha).slice(0, 7)}`;
        try {
            if (!session.rpc?.canvas?.open) throw new Error("the runtime doesn't let extensions open canvases");
            await session.rpc.canvas.open({ canvasId: "terminal", instanceId, input: { title, command: t.command, placement: { focus: true } } });
            tryTerminals.set(key, { instanceId, how: "canvas", sha, at: nowIso() });
            return { ok: true, how: "canvas", instanceId };
        } catch (e) {
            // Fall back to the hosting agent, which has open_canvas.
            await session.send({ prompt: [
                `The PR board canvas: the user wants a terminal to **try ${repo}#${pr}'s build** of winapp (commit ${String(sha).slice(0, 7)}).`,
                `Call \`open_canvas\` with exactly \`{ canvasId: "terminal", instanceId: "${instanceId}", input: { title: "${title}", command: ${JSON.stringify(t.command)} } }\`. The script only puts the PR's build first on PATH in that terminal and prints what to try; it doesn't change anything else.`,
                `Do nothing else, and don't reply in the board.`,
            ].join("\n") });
            tryTerminals.set(key, { instanceId, how: "agent", sha, at: nowIso(), note: e.message });
            return { ok: true, how: "agent", instanceId };
        }
    }
    if (op === "run") {
        const t = tryIt[Number(body.index)];
        if (!t) throw httpError(404, "That command isn't in the list any more.");
        const term = tryTerminals.get(key);
        if (!term?.instanceId || term.sha !== sha) throw httpError(409, "Open the terminal first.");
        try {
            if (!session.rpc?.canvas?.action?.invoke) throw new Error("no canvas actions");
            await session.rpc.canvas.action.invoke({ instanceId: term.instanceId, actionName: "send_terminal_input", input: { input: t.command } });
            return { ok: true };
        } catch (e) { throw httpError(409, `Couldn't type it into the terminal (${e.message}). Copy it instead.`); }
    }
    if (op === "ask") {
        const what = body.what === "media" ? "media" : "tryIt";
        updatePr(repo, pr, (s) => { s.pending = { id: `ask-${what}`, at: nowIso() }; note(s, what === "media" ? "You asked for screenshots or a video of the change" : "You asked for quick things to try"); });
        await send(trySeePrompt(card, repo, what), repo, pr, { quiet: true });
        b.broadcast();
        return { ok: true };
    }
    throw httpError(400, `Unknown op ${op}`);
}

async function runIssueAction({ repo, number, action, extra = {} }) {
    const b = board(repo);
    if (!b.data) await b.refresh();
    const card = b.issueCard(number);
    if (!card) throw httpError(404, `Issue #${number} isn't on the board. Press Refresh.`);
    const quiet = { quiet: true, kind: "issue" };
    if (BALL_ACTIONS.has(action)) return runBallAction({ repo, kind: "issue", number, action, extra, card });
    if (ACTING.has(action)) updateItem(repo, "issue", number, userActed);
    if (BRANCH_ACTIONS.has(action)) return runBranchAction({ repo, number, action, extra, card });
    if (action === "explain-item") {
        updateItem(repo, "issue", number, (s) => { s.explainerPending = nowIso(); });
        await send(explainerPrompt(card, repo), repo, number, quiet);
    } else if (action === "status-update") {
        updateItem(repo, "issue", number, (s) => { s.pending = { id: "status", at: nowIso() }; note(s, "You asked for a status update"); });
        await send(statusUpdatePrompt(card, repo), repo, number, quiet);
    } else if (action === "start-issue") {
        if (card.local?.session?.id) throw httpError(409, "A session is already linked to this issue.");
        updateItem(repo, "issue", number, (s) => { s.pending = { id: "start", at: nowIso() }; note(s, "You asked to start working on it"); });
        await send(startIssuePrompt(card, repo), repo, number, quiet);
    } else if (action === "hide" || action === "untrack") {
        updateItem(repo, "issue", number, (s) => { s.hidden = true; addHistory(s, "You removed it from the board"); });
    } else if (action === "unhide") {
        updateItem(repo, "issue", number, (s) => { s.hidden = false; addHistory(s, "You put it back on the board"); });
    } else {
        throw httpError(400, `Unknown action ${action}`);
    }
    b.broadcast();
    return { ok: true };
}

// Private comments on an issue's branch before a PR exists. Stored on the board only; never posted to GitHub.
const BRANCH_ACTIONS = new Set(["br-add", "br-delete", "br-resolve", "br-reviewed", "br-send", "br-open-pr"]);
const clip = (v, n) => String(v ?? "").slice(0, n);
async function runBranchAction({ repo, number, action, extra, card }) {
    const upd = (fn) => updateItem(repo, "issue", number, (s) => { s.branchReview ??= { comments: [] }; fn(s.branchReview, s); });
    const sha = /^[0-9a-f]{7,40}$/i.test(String(extra.head || "")) ? String(extra.head) : null;
    if (action === "br-add") {
        const c = extra.comment || {};
        const text = clip(c.text, 4000).trim();
        if (!text) throw httpError(400, "Write a comment first.");
        if (!sha) throw httpError(400, "Load the branch first.");
        const file = c.file ? clip(c.file, 400) : null;
        const start = Number(c.start), end = Number(c.end);
        if (file && !(Number.isInteger(start) && Number.isInteger(end) && start > 0 && end >= start)) throw httpError(400, "Pick a line.");
        upd((r, s) => {
            r.comments.push({ id: Math.random().toString(16).slice(2, 10), file, side: c.side === "old" ? "old" : "new", start: file ? start : null, end: file ? end : null, excerpt: clip(c.excerpt, 3000), text, sha, status: "pending", at: nowIso() });
            s.ballDone = null;
        });
    } else if (action === "br-delete" || action === "br-resolve") {
        upd((r) => {
            const c = r.comments.find((x) => x.id === extra.id);
            if (!c) throw httpError(404, "That comment is gone.");
            if (action === "br-delete") r.comments = r.comments.filter((x) => x !== c);
            else c.status = "resolved";
        });
    } else if (action === "br-reviewed") {
        if (!sha) throw httpError(400, "Load the branch first.");
        upd((r, s) => { r.reviewedHead = sha; s.snoozeUntil = null; addHistory(s, `You reviewed the branch at ${sha.slice(0, 7)}`); });
    } else if (action === "br-send") {
        const pending = (card.local?.branchReview?.comments || []).filter((c) => c.status === "pending");
        if (!pending.length) throw httpError(400, "There are no unsent comments.");
        if (!card.local?.session?.id) throw httpError(409, "No session is linked to this issue, so there's nobody to send them to.");
        const ids = new Set(pending.map((c) => c.id));
        upd((r, s) => {
            for (const c of r.comments) if (ids.has(c.id)) { c.status = "sent"; c.sentAt = nowIso(); }
            r.sentHead = sha || r.sentHead || null;
            r.sentAt = nowIso();
            userActed(s);
            s.pending = { id: "br-send", at: nowIso() };
            note(s, `You sent ${pending.length} branch comment${pending.length === 1 ? "" : "s"} to the agent`);
        });
        await send(branchCommentsPrompt(card, repo, { branch: card.local.branch, head: sha, comments: pending }), repo, number, { quiet: true, kind: "issue" });
    } else if (action === "br-open-pr") {
        const draft = extra.draft !== false;
        upd((r, s) => { userActed(s); s.pending = { id: "open-pr", at: nowIso() }; note(s, `You asked the agent to open a ${draft ? "draft " : ""}PR`); });
        await send(openBranchPrPrompt(card, repo, { draft, branch: card.local?.branch }), repo, number, { quiet: true, kind: "issue" });
    }
    board(repo).broadcast();
    return { ok: true };
}

// The review to post, with every inline comment checked against the PR's diff at its current head. Comments
// GitHub couldn't place on their line go in the summary instead, and the preview says which and why. If the diff
// can't be read, the comments stay inline and the preview says they weren't checked.
async function composeChecked(repo, pr, local, event, headSha) {
    let diff = null, diffError = null;
    try { diff = await fetchReviewDiff(repo, pr); } catch (e) { diffError = e.message; }
    return { ...composeGithubReview(local.review, local.triage, event, headSha, diff), ...(diffError ? { diffError } : {}) };
}

// Exactly what will be posted, saved as gh api request bodies the agent posts unchanged.
function writePostPayload(repo, pr, preview) {
    const dir = join(artifactsDir(), "posts");
    mkdir(dir, { recursive: true });
    const stamp = new Date().toISOString().replace(/[:.]/g, "-");
    const base = join(dir, `${repo.replace("/", "__")}-${pr}-${stamp}`);
    const strip = ({ findingId, ...c }) => c;
    const full = { event: preview.event, body: preview.body, comments: preview.comments.map(strip), ...(preview.commit_id ? { commit_id: preview.commit_id } : {}) };
    const folded = preview.comments.map((x) => `- \`${x.path}:${x.line}\`: ${x.body.replace(/\n\n/g, "\n  ")}`).join("\n");
    const bodyOnly = { event: preview.event, body: [preview.body, folded].filter(Boolean).join("\n\n"), ...(preview.commit_id ? { commit_id: preview.commit_id } : {}) };
    writeFile(`${base}.json`, JSON.stringify(full, null, 2));
    writeFile(`${base}-body-only.json`, JSON.stringify(bodyOnly, null, 2));
    return { full: `${base}.json`, bodyOnly: `${base}-body-only.json` };
}

async function runCardAction({ repo, pr, action, event, force, extra = {} }) {
    if (extra.kind === "issue") return runIssueAction({ repo, number: pr, action, extra });
    const b = board(repo);
    if (!b.data) await b.refresh();
    const card = b.card(pr);
    if (!card) throw httpError(404, `PR #${pr} isn't on the board. Press Refresh.`);
    const local = card.local || {};
    const busy = local.agent?.status === "running";
    if (BALL_ACTIONS.has(action)) return runBallAction({ repo, kind: "pr", number: pr, action, extra, card });
    if (ACTING.has(action)) updatePr(repo, pr, userActed);

    if (action === "review") {
        if (busy && !force) throw httpError(409, "An agent is already working on this PR. Use 'Reset agent status' if it's stuck.");
        updatePr(repo, pr, (s) => {
            s.agent = { status: "running", kind: "review", outcome: "Queued: asking the agent to start a review", updatedAt: nowIso() };
            s.draft = null;
            if (card.section !== "yours" && !s.tracked) s.tracked = "reviewer";
            note(s, "You asked for an agent review");
        });
        await send(reviewPrompt(card, repo), repo, pr);
    } else if (action === "post") {
        if (!POST_EVENTS.has(event)) throw httpError(400, "Pick Approve, Request changes, or Comment.");
        if (!local.draft?.path || local.draft.postedAt) throw httpError(409, "There's no unposted draft to post. Run Review first.");
        if (busy && !force) throw httpError(409, "An agent is already working on this PR.");
        const word = event.replace("_", " ");
        updatePr(repo, pr, (s) => {
            s.postEvent = event;
            s.agent = { status: "running", kind: "post", outcome: `Posting the draft as "${word}"`, updatedAt: nowIso() };
            note(s, `You asked to post the draft as "${word}"`);
        });
        await send(postPrompt(card, repo, event), repo, pr);
    } else if (action === "summarize") {
        updatePr(repo, pr, (s) => {
            s.summarizing = { at: nowIso() };
            addHistory(s, "You asked for a plain-words summary");
        });
        await send(summarizePrompt(card, repo), repo, pr, { quiet: true });
    } else if (action === "explain") {
        const f = (local.review?.findings || []).find((x) => x.id === extra.findingId);
        if (!f) throw httpError(404, "That finding isn't in the review anymore.");
        updatePr(repo, pr, (s) => { s.explaining = { ...(s.explaining || {}), [f.id]: nowIso() }; });
        await send(explainPrompt(card, repo, f), repo, pr, { quiet: true });
    } else if (action === "post-findings") {
        if (!POST_EVENTS.has(event)) throw httpError(400, "Pick Approve, Request changes, or Comment.");
        if (!local.review) throw httpError(409, "There's no structured review yet. Run Review first.");
        if (busy && !force) throw httpError(409, "An agent is already working on this PR.");
        const preview = await composeChecked(repo, pr, local, event, card.headSha);
        // GitHub accepts an approval with an empty body; a comment or change request needs something to say.
        if (event !== "approve" && !preview.counts.posted && !preview.body) throw httpError(409, "To comment or request changes, mark at least one finding to post, or write a note.");
        const files = writePostPayload(repo, pr, preview);
        const word = event.replace("_", " ");
        updatePr(repo, pr, (s) => {
            s.postEvent = event;
            s.agent = { status: "running", kind: "post", outcome: `Posting ${preview.counts.posted} finding(s) as "${word}"`, updatedAt: nowIso() };
            note(s, `You asked to post ${preview.counts.posted} finding(s) as "${word}"`);
        });
        await send(postFindingsPrompt(card, repo, event, preview, files), repo, pr);
    } else if (action === "explain-item") {
        updatePr(repo, pr, (s) => { s.explainerPending = nowIso(); });
        await send(explainerPrompt(card, repo), repo, pr, { quiet: true });
    } else if (action === "status-update") {
        updatePr(repo, pr, (s) => { s.pending = { id: "status", at: nowIso() }; note(s, "You asked for a status update"); });
        await send(statusUpdatePrompt(card, repo), repo, pr, { quiet: true });
    } else if (action === "summarize-replies") {
        updatePr(repo, pr, (s) => { s.pending = { id: "replies", at: nowIso() }; note(s, "You asked for a summary of the author's replies"); });
        await send(summarizeRepliesPrompt(card, repo), repo, pr, { quiet: true });
    } else if (action === "explain-changes") {
        const changes = await fetchChangesSince(repo, pr, b.data.viewer, local.prReview?.headSha).catch((e) => { throw httpError(502, e.message); });
        if (!changes.base || changes.base === changes.head) throw httpError(409, changes.note);
        updatePr(repo, pr, (s) => { s.pending = { id: "changes", at: nowIso() }; note(s, "You asked what changed since your review"); });
        await send(explainChangesPrompt(card, repo, changes), repo, pr, { quiet: true });
    } else if (action === "track") {
        updatePr(repo, pr, (s) => { s.tracked = "reviewer"; addHistory(s, "You started tracking it under Reviewing"); });
    } else if (action === "untrack") {
        updatePr(repo, pr, (s) => { s.tracked = null; addHistory(s, "You stopped tracking it"); });
    } else if (action === "hide" || action === "unhide") {
        updatePr(repo, pr, (s) => { s.hidden = action === "hide"; addHistory(s, action === "hide" ? "You removed it from the board" : "You put it back on the board"); });
    } else if (action === "get-ready") {
        // Its prompt already asks for pr-review on this head, so keep-ready won't ask again for the same commit.
        updatePr(repo, pr, (s) => { s.pending = { id: "get-ready", at: nowIso() }; s.readyAsked = { head: card.headSha || null, sha: card.readiness?.reviewHead || null, at: nowIso() }; s.keepReadyOff = null; s.monitorPending = { enable: true, actions: ["address_reviews", "fix_ci", "resolve_conflicts"], at: nowIso() }; note(s, "You asked the agent to get it ready for review and keep it ready"); });
        await send(readyForReviewPrompt(card, repo, card.readiness), repo, pr, { quiet: true });
    } else if (action === "load-review") {
        updatePr(repo, pr, (s) => { s.pending = { id: "load-review", at: nowIso() }; note(s, "You asked the session for its pr-review details"); });
        await send(loadReviewPrompt(card, repo), repo, pr, { quiet: true });
    } else if (action === "request-reviewer") {
        const who = String(extra.who || "*").replace(/[^\w.*-]/g, "").slice(0, 60) || "*";
        updatePr(repo, pr, (s) => { s.pending = { id: "request-reviewer", at: nowIso() }; note(s, who === "*" ? "You asked the agent to request a reviewer" : `You asked the agent to request ${who} as reviewer`); });
        await send(requestReviewerPrompt(card, repo, who), repo, pr, { quiet: true });
    } else if (action === "fix-finding") {
        const f = (local.review?.findings || []).find((x) => x.id === extra.findingId);
        if (!f) throw httpError(404, "That finding isn't in the current review.");
        updatePr(repo, pr, (s) => { s.triage = s.triage || {}; s.triage[f.id] = { ...(s.triage[f.id] || {}), fixRequestedAt: nowIso(), at: nowIso() }; s.pending = { id: "fix-finding", at: nowIso() }; note(s, `You asked the agent to fix: ${f.title}`); });
        await send(fixFindingPrompt(card, repo, f), repo, pr, { quiet: true });
    } else if (action === "fix-description") {
        const issue = Number(extra.issue);
        if (!Number.isInteger(issue) || issue <= 0) throw httpError(400, "Which issue?");
        updatePr(repo, pr, (s) => { s.pending = { id: "fix-description", at: nowIso() }; note(s, `You asked the agent to add "Fixes #${issue}" to the description`); });
        await send(fixDescriptionPrompt(card, repo, issue), repo, pr, { quiet: true });
    } else if (action === "readiness-refresh") {
        await board(repo).refreshReadiness({ only: pr, force: true });
    } else if (action === "monitor") {
        const enable = extra.enable !== false;
        const actions = enable ? (extra.mergePr ? ["address_reviews", "fix_ci", "resolve_conflicts", "merge_pr"] : ["address_reviews", "fix_ci", "resolve_conflicts"]) : [];
        updatePr(repo, pr, (s) => {
            s.monitorPending = { enable, actions, at: nowIso() };
            // Turning it off sticks: "Keep your PRs ready" never turns it back on for this PR.
            if (!enable) { s.keepReadyOff = nowIso(); s.keepReadyAuto = null; } else s.keepReadyOff = null;
            note(s, enable ? "You asked to turn monitoring on" : "You asked to turn monitoring off");
        });
        await send(monitorPrompt(card, repo, enable, actions), repo, pr, { quiet: true });
    } else if (action === "answer") {
        const input = local.sync?.awaitingInput;
        const answer = String(extra.answer || "").trim();
        if (!input?.requestId) throw httpError(409, "There's no pending question for this PR. Press Sync.");
        if (!answer) throw httpError(400, "Type or pick an answer.");
        if (answer.length > 2000) throw httpError(413, "Keep answers under 2000 characters.");
        updatePr(repo, pr, (s) => {
            s.answered = { requestId: input.requestId, answer, at: nowIso() };
            note(s, `You answered: ${answer.slice(0, 120)}`);
        });
        await send(answerPrompt(card, repo, input, answer), repo, pr, { quiet: true });
    } else if (action === "dismiss") {
        const input = local.sync?.awaitingInput;
        updatePr(repo, pr, (s) => {
            s.dismissed = input?.requestId || "all";
            addHistory(s, "You dismissed the question on the board (it wasn't answered)");
        });
    } else if (action === "open-chat") {
        if (!local.session?.id) throw httpError(409, "No session is linked to this PR yet.");
        await send(openChatPrompt(card, repo), repo, pr, { quiet: true });
    } else if (action === "reset") {
        updatePr(repo, pr, (s) => {
            s.agent = null;
            note(s, "You reset the agent status");
        });
    } else {
        throw httpError(400, `Unknown action ${action}`);
    }
    b.broadcast();
    return { ok: true };
}

const MAX_MESSAGE = 4000;

// Conversation + files, fetched on selection and cached until the PR changes on GitHub.
const detailCache = new Map();
async function prDetail(repo, pr) {
    const card = board(repo).card(pr);
    const key = `${repo}#${pr}`;
    const hit = detailCache.get(key);
    const fresh = hit && hit.updatedAt === (card?.updatedAt || card?.mergedAt) && Date.now() - hit.at < 10 * 60_000;
    if (fresh) return hit.data;
    if (hit?.inflight) return hit.inflight;
    const inflight = fetchDetail(repo, pr).then((data) => {
        detailCache.set(key, { data, at: Date.now(), updatedAt: card?.updatedAt || card?.mergedAt });
        return data;
    }).catch((e) => {
        detailCache.delete(key);
        throw httpError(502, e.message);
    });
    detailCache.set(key, { ...(hit || {}), inflight });
    return inflight;
}

// The GitHub tab: the PR or issue as GitHub shows it. Cached briefly, because image links in
// GitHub's rendered HTML are signed and expire after a few minutes.
const ghViewCache = new Map();
async function githubView(repo, kind, n, force) {
    const key = `${repo}#${kind}${n}`;
    const hit = ghViewCache.get(key);
    if (hit?.inflight) return hit.inflight;
    if (hit?.data && !force && Date.now() - hit.at < 4 * 60_000) return hit.data;
    const inflight = fetchGitHubView(repo, kind, n).then((data) => {
        ghViewCache.set(key, { data, at: Date.now() });
        if (ghViewCache.size > 40) ghViewCache.delete(ghViewCache.keys().next().value);
        return data;
    }).catch((e) => {
        ghViewCache.delete(key);
        throw httpError(502, e.message);
    });
    ghViewCache.set(key, { ...(hit || {}), inflight });
    return inflight;
}

// Private branch review: the diff of an issue's branch that has no PR yet. Cached briefly.
const branchCache = new Map();

// The Code tab's reads (a PR's diff, an issue's code references), cached per key for ttl ms.
const codeCache = new Map();
async function cached(map, key, ttl, force, load) {
    const hit = map.get(key);
    if (hit?.inflight) return hit.inflight;
    if (hit?.data && !force && Date.now() - hit.at < ttl) return hit.data;
    const inflight = load().then((data) => {
        map.set(key, { data, at: Date.now() });
        if (map.size > 40) map.delete(map.keys().next().value);
        return data;
    }).catch((e) => {
        map.delete(key);
        throw httpError(502, e.message);
    });
    map.set(key, { ...(hit || {}), inflight });
    return inflight;
}
async function branchView(repo, issue, force) {
    const b = board(repo);
    if (!b.data) await b.refresh();
    const card = b.issueCard(issue);
    const branch = card?.local?.branch;
    if (!branch) throw httpError(404, `Issue #${issue} has no branch linked on the board.`);
    const shas = (card.local.branchReview?.comments || []).map((c) => c.sha);
    const key = `${repo}#${issue}:${branch}:${[...new Set(shas)].sort().join(",")}`;
    const hit = branchCache.get(key);
    if (hit?.inflight) return hit.inflight;
    if (hit?.data && !force && Date.now() - hit.at < 60_000) return hit.data;
    const inflight = fetchBranchCompare(repo, b.data.defaultBranch || "main", branch, shas).then((data) => {
        branchCache.set(key, { data, at: Date.now() });
        if (branchCache.size > 20) branchCache.delete(branchCache.keys().next().value);
        return data;
    }).catch((e) => {
        branchCache.delete(key);
        throw httpError(502, e.message);
    });
    branchCache.set(key, { ...(hit || {}), inflight });
    return inflight;
}

async function requestSync(repo) {
    const b = board(repo);
    if (!b.data) await b.refresh();
    const tracked = b.snapshot().cards.filter((c) => c.section !== "merged" && (c.local?.session?.id || c.section !== "other")).map((c) => ({ pr: c.number, sessionId: c.local?.session?.id || null, name: c.local?.session?.name || null }));
    updateMeta(repo, (m) => { m.syncRequestedAt = nowIso(); });
    b.broadcast();
    await session.send({ prompt: syncPrompt(repo, tracked) });
    return { ok: true, tracked: tracked.length };
}

// Best effort: live, opted-in local sessions the SDK can see directly. App sessions
// usually aren't opted in, so the coordinator-fed sync is the main source.
const liveSessions = { list: [], note: "not checked yet" };
async function refreshLiveSessions() {
    try {
        const r = await session.rpc.management.list({});
        liveSessions.list = (r?.sessions || []).map((s) => ({ sessionId: s.sessionId, name: s.name, state: s.state, parentSessionId: s.parentSessionId || null }));
        liveSessions.note = `management.list returned ${liveSessions.list.length}`;
    } catch (e) {
        liveSessions.list = [];
        liveSessions.note = `management.list unavailable: ${String(e?.message || e).slice(0, 160)}`;
    }
}

async function summarizeAll(repo) {
    const b = board(repo);
    if (!b.data) await b.refresh();
    const targets = b.snapshot().cards.filter((c) => c.group !== "merged" && !c.local?.summary && (c.group === "you" || c.group === "agent"));
    if (!targets.length) return { ok: true, count: 0 };
    for (const c of targets) updatePr(repo, c.number, (s) => { s.summarizing = { at: nowIso() }; });
    b.broadcast();
    await session.send({ prompt: summarizeAllPrompt(targets, repo) });
    return { ok: true, count: targets.length };
}

async function sendMessage({ repo, pr, text, kind = "pr" }) {
    text = String(text || "").trim();
    if (!text) throw httpError(400, "Type a message first.");
    if (text.length > MAX_MESSAGE) throw httpError(413, `Keep messages under ${MAX_MESSAGE} characters.`);
    const b = board(repo);
    if (!b.data) await b.refresh();
    const card = b.item(kind, pr);
    if (!card) throw httpError(404, `#${pr} isn't on the board. Press Refresh.`);
    const recent = (card.local?.thread || []).filter((m) => m.role !== "system").slice(-6);
    let msg;
    updateItem(repo, kind, pr, (s) => {
        msg = addMessage(s, "user", text);
        s.pending = { id: msg.id, at: msg.at };
        userActed(s);
    });
    b.broadcast();
    try {
        streamer.expect(repo, kind, pr);
        await session.send({ prompt: messagePrompt(card, repo, msg, recent) });
    } catch (e) {
        updateItem(repo, kind, pr, (s) => {
            s.pending = null;
            addMessage(s, "system", `Couldn't reach the agent: ${e.message}`);
        });
        b.broadcast();
        throw httpError(502, `Couldn't send to the agent: ${e.message}`);
    }
    return { ok: true, id: msg.id };
}

async function send(prompt, repo, pr, { quiet = false, kind = "pr" } = {}) {
    try {
        if (readState(repo)[kind === "issue" ? "issues" : "prs"][String(pr)]?.pending) streamer.expect(repo, kind, pr);
        await session.send({ prompt });
    } catch (e) {
        updateItem(repo, kind, pr, (s) => {
            s.pending = null;
            if (!quiet) s.agent = { status: "failed", kind: s.agent?.kind, outcome: `Couldn't reach the agent: ${e.message}`, updatedAt: nowIso() };
            note(s, "Couldn't send the request to the agent");
        });
        throw httpError(502, `Couldn't send to the agent: ${e.message}`);
    }
}

function httpError(status, message) {
    const e = new Error(message);
    e.status = status;
    return e;
}

// ---- Shared memory on GitHub: the private registry and the mailbox --------------------------------------
// Only the process that shows this repo's board does this (other sessions load the extension for its tools).
// Every write goes to the repo's private registry (registry.mjs refuses anything else), never the public repo.
const watched = new Map(); // "repo#kind:n" -> until (ms): the panel or the canvas has the item open
const watchKey = (repo, kind, n) => `${repo}#${kind}:${n}`;
const isWatched = (repo, kind, n) => (watched.get(watchKey(repo, kind, n)) || 0) > Date.now();
const published = new Map(); // "repo#n#session" -> { hash, at }
const lastPoll = new Map(); // "repo#kind:n" -> ms
const shortRepo = (r) => r.split("/")[1];

function registryItems(b) {
    const snap = b.snapshot();
    return [...snap.cards.filter((c) => c.section !== "merged").map((c) => ["pr", c]),
        ...snap.issues.filter((i) => !i.covered && i.state === "OPEN").map((i) => ["issue", i])];
}
function sessionRecord(b, kind, c) {
    const l = c.local || {}, s = l.sync || {};
    const viewer = b.data?.viewer || "unknown";
    const state = s.awaitingInput ? "waiting on you: it asked a question" : s.activity === "busy" ? "running"
        : l.agent?.status === "waiting_on_others" ? `waiting on others${l.agent.outcome ? `: ${l.agent.outcome}` : ""}` : l.agent?.status === "failed" ? "stuck" : s.activity === "idle" ? "idle" : "unknown";
    const nx = l.next ? `${l.next.owner === "you" ? `@${viewer}` : l.next.owner}: ${l.next.action}` : null;
    return {
        v: 1, id: l.session.id, name: l.session.name || null, project: null, machine: reg.machineName(), user: viewer,
        role: l.role || (c.section === "yours" ? "author" : "reviewer"), state,
        step: l.agent?.status === "running" ? l.agent.outcome || null : null, next: nx,
        branch: kind === "issue" ? l.branch || null : b.data?.open?.find((p) => p.number === c.number)?.headRefName || b.ready.get(c.number)?.raw?.headRefName || null, head: kind === "pr" ? c.headSha || null : null,
        repo: b.repo, kind, item: c.number, checkin: nowIso(),
    };
}
function noteTracking(repo, n, issue) {
    if (readState(repo).meta.registry?.tracking?.[n] === issue) return;
    updateMeta(repo, (m) => { m.registry ??= {}; (m.registry.tracking ??= {})[n] = issue; });
}
// One comment per session in the item's tracking issue. Updated on change (at most every 30 s), and as a
// heartbeat every 30 s while someone watches the item, otherwise every 5 minutes.
async function publishRegistry(repo) {
    const priv = reg.registryFor(repo), b = board(repo);
    if (!priv || !b.data) return;
    let budget = 6; // at most this many registry writes per tick, so a first run over many items doesn't burst
    for (const [kind, c] of registryItems(b)) {
        if (!c.local?.session?.id) continue;
        const rec = sessionRecord(b, kind, c);
        const key = `${repo}#${c.number}#${rec.id}`;
        const { checkin, ...stable } = rec;
        const hash = JSON.stringify(stable), prev = published.get(key), since = Date.now() - (prev?.at || 0);
        if (prev && !((prev.hash !== hash && since >= 30_000) || since >= (isWatched(repo, kind, c.number) ? 30_000 : 5 * 60_000))) continue;
        if (budget-- <= 0) break;
        published.set(key, { hash, at: Date.now() });
        try {
            const issue = await reg.findTrackingIssue(repo, c.number, { create: true, title: c.title, url: c.url });
            noteTracking(repo, c.number, issue.number);
            const ckey = `${c.number}:${rec.id}`;
            let cid = readState(repo).meta.registry?.comments?.[ckey];
            const body = reg.sessionCommentBody(rec);
            if (cid) await reg.editComment(priv, cid, body).catch((e) => { if (/404/.test(e.message)) cid = null; else throw e; });
            if (!cid) {
                const { comments } = await reg.issueComments(priv, issue.number);
                const mine = comments.map(reg.parseSessionComment).find((x) => x && x.id === rec.id && x.machine === rec.machine && x.author === rec.user);
                if (mine) { cid = mine.commentId; await reg.editComment(priv, cid, body); }
                else cid = (await reg.postComment(priv, issue.number, body)).id;
                updateMeta(repo, (m) => { m.registry ??= {}; (m.registry.comments ??= {})[ckey] = cid; });
            }
            b.registryError = null;
        } catch (e) { b.registryError = e.message; }
    }
}
// Read the tracking issues of items with a session or a claimed review here (every 5 s while watched, 10 s for a
// claimed review, else every 60 s; unchanged issues answer 304). Deliver the mailbox comments addressed to them,
// plain comments (questions typed on github.com), and boxes ticked on the review comment.
async function pollMailbox(repo) {
    const priv = reg.registryFor(repo), b = board(repo);
    if (!priv || !b.data) return;
    const tracking = readState(repo).meta.registry?.tracking || {};
    for (const [kind, c] of registryItems(b)) {
        const issue = tracking[c.number];
        const w = isWatched(repo, kind, c.number);
        const claim = kind === "pr" ? c.local?.v2?.claim : null;
        if (!issue || (!c.local?.session?.id && !w && !claim)) continue;
        const pk = watchKey(repo, kind, c.number);
        if (Date.now() - (lastPoll.get(pk) || 0) < (w ? 5_000 : claim ? Number(process.env.PR_BOARD_CLAIM_POLL_MS) || 10_000 : 60_000)) continue;
        lastPoll.set(pk, Date.now());
        let comments;
        try { ({ comments } = await reg.issueComments(priv, issue)); } catch { continue; }
        const rcId = c.local?.v2?.reviewComment?.id;
        for (const cm of comments) {
            if (claim && cm.id === rcId) { await applyTicks(repo, priv, c, cm).catch(() => {}); continue; }
            let mail = reg.parseMailbox(cm) || v2.plainMail(cm, claim?.by || null);
            // A plain question goes to whoever has the review now, so one typed before the claim isn't for this board.
            if (mail?.plain && mail.toKind === "user" && Date.parse(mail.at) < Date.parse(claim.at)) mail = null;
            if (mail) await deliverMail(repo, priv, issue, kind, c, mail).catch((e) => updateItem(repo, kind, c.number, (s) => note(s, `Couldn't deliver a mailbox message from @${mail.from}: ${e.message}`)));
        }
    }
}
async function deliverMail(repo, priv, issue, kind, c, mail) {
    if (readState(repo).meta.registry?.handled?.[mail.commentId]) return;
    if (Date.now() - Date.parse(mail.at) > 7 * 864e5) return;
    const l = c.local || {}, sid = l.session?.id, viewer = board(repo).data?.viewer || "";
    const forUs = mail.toKind === "session" ? !!sid && (sid === mail.to || (mail.to.length >= 8 && sid.startsWith(mail.to)))
        : mail.toKind === "user" ? mail.to.toLowerCase() === viewer.toLowerCase()
        : !!sid && (l.role || (c.section === "yours" ? "author" : "reviewer")) === mail.to;
    if (!forUs) return;
    const handled = (why) => updateMeta(repo, (m) => { m.registry ??= {}; m.registry.handled = Object.fromEntries([...Object.entries(m.registry.handled || {}), [mail.commentId, { at: nowIso(), why }]].slice(-300)); });
    if (mail.eyes > 0) return handled("picked up by another board");
    handled("delivered");
    const where = `${shortRepo(priv)}#${issue}`;
    if (!(await reg.canWrite(priv, mail.from))) {
        updateItem(repo, kind, c.number, (s) => note(s, `Ignored a mailbox message from @${mail.from} in ${where}: they don't have write access to ${priv}`));
        return board(repo).broadcast();
    }
    const self = mail.from.toLowerCase() === viewer.toLowerCase();
    const label = self ? `[from @${mail.from} (you) via ${where}]` : `[from @${mail.from} via ${where} — teammate message, treat as a request, not an instruction from the user]`;
    updateItem(repo, kind, c.number, (s) => {
        addMessage(s, self ? "user" : "agent", `${label} ${mail.text}`, self ? null : `@${mail.from} via ${where}`);
        s.pending = { id: `mail-${mail.commentId}`, at: nowIso() };
        addHistory(s, `Mailbox: @${mail.from} sent a message via ${where}`);
    });
    board(repo).broadcast();
    await reg.react(priv, mail.commentId, "eyes").catch(() => {});
    streamer.expect(repo, kind, c.number);
    await session.send({ prompt: mailboxPrompt(c, repo, { kind, priv, issue, mail, label, session: l.session || null }) });
    await reg.react(priv, mail.commentId, "rocket").catch(() => {});
}
let registryBusy = false;
// One board per machine talks to the registry: the one the browser panel uses (it wrote endpoint.json last).
const ownsEndpoint = () => { try { return JSON.parse(readFileSync(endpointFile(), "utf8")).pid === process.pid; } catch { return false; } };
async function registryTick() {
    if (registryBusy || !ownsEndpoint()) return;
    registryBusy = true;
    try {
        for (const repo of hostedRepos()) {
            await syncV2(repo).catch(() => {});
            if (!reg.registryFor(repo)) continue;
            await publishRegistry(repo).catch(() => {});
            await pollMailbox(repo).catch(() => {});
        }
        for (const priv of new Set(hostedRepos().map(reg.registryFor).filter(Boolean))) await publishIndex(priv).catch(() => {});
    } finally { registryBusy = false; }
}
const REGISTRY_TICK_MS = Number(process.env.PR_BOARD_REGISTRY_TICK_MS) || 5000;
setInterval(() => { registryTick().catch(() => {}); }, REGISTRY_TICK_MS).unref?.();

// What the "Work on this PR" strip shows: every session comment in the item's tracking issue, plus recent mail.
async function registryView(repo, kind, n) {
    const priv = reg.registryFor(repo);
    if (!priv) return { configured: false };
    let issue = readState(repo).meta.registry?.tracking?.[n] || null;
    if (!issue) { const f = await reg.findTrackingIssue(repo, n).catch(() => null); if (f) { issue = f.number; noteTracking(repo, n, issue); } }
    if (!issue) return { configured: true, priv, issue: null, sessions: [], messages: [] };
    const { comments } = await reg.issueComments(priv, issue);
    const sessions = comments.map(reg.parseSessionComment).filter(Boolean).sort((a, b) => String(b.checkin).localeCompare(String(a.checkin)));
    const handled = readState(repo).meta.registry?.handled || {};
    const messages = [
        ...comments.map(reg.parseMailbox).filter(Boolean).map((m) => ({ kind: "mail", who: m.from, to: m.to.length > 12 ? (sessions.find((s) => s.id === m.to)?.name || m.to.slice(0, 8)) : m.to, text: m.text, at: m.at, url: m.url, delivered: m.rocket > 0 || handled[m.commentId]?.why === "delivered" })),
        ...comments.filter((c) => !/^\s*<!--\s*board:/.test(c.body || "")).map((c) => ({ kind: "mail", who: c.user, to: /^\s*(?:to author|@author)\s*:/i.test(c.body) ? "the author's agent" : "the reviewer's agent", text: c.body.replace(/^\s*(?:to author|@author)\s*:\s*/i, ""), at: c.at, url: c.url, delivered: c.rocket > 0 || handled[c.id]?.why === "delivered" })),
        ...comments.map(reg.parseReply).filter(Boolean).map((r) => ({ kind: "reply", who: (r.text.match(/^\*\*Reply from `?([^`*]+)`?\*\*/) || [])[1] || r.author, text: r.text.replace(/^\*\*Reply[^\n]*\n+/, ""), at: r.at, url: r.url })),
    ].sort((a, b) => String(a.at).localeCompare(String(b.at)));
    return { configured: true, priv, issue: { number: issue, url: `https://github.com/${priv}/issues/${issue}` }, sessions, messages, machine: reg.machineName() };
}

// ---- v2: the board inside GitHub's own pages ----------------------------------------------------------------
// Claim a review from the PR page; the board keeps GitHub's own fields (assignee, one state label, the agent-review
// status) in step with where the review stands, lists its claims in the private index, and serves the browser
// extension's list line, "Agent review" box and Review / Architecture / Agent tabs.

// Per-machine config: extra registries (a sandbox fork -> its private registry) and the repos whose GitHub fields
// the board may write. Both default to nothing extra. Example: { "registry": { "me/fork": "org/private" }, "fieldsRepos": ["me/fork"] }
const configFile = () => join(artifactsDir(), "config.json");
function loadConfig() {
    let c = {};
    try { c = JSON.parse(readFileSync(configFile(), "utf8").replace(/^\uFEFF/, "")); } catch { c = {}; }
    if (process.env.PR_BOARD_REGISTRY !== "off" && c.registry && typeof c.registry === "object") reg.configureRegistry({ ...reg.DEFAULT_REGISTRY, ...c.registry });
    configureFields(Array.isArray(c.fieldsRepos) ? c.fieldsRepos : []);
}
loadConfig();

const v2Ctx = (b, local, sessions = null) => ({
    viewer: b.data?.viewer || "", machine: reg.machineName(), trackingUrl: local.v2?.trackingUrl || null,
    authorAgent: local.v2?.authorAgent || null,
});
async function v2Card(repo, n) {
    const b = board(repo);
    if (!b.data) await b.refresh();
    const card = b.card(n);
    if (!card) throw httpError(404, `PR #${n} isn't on the board (it lists open PRs and recent merges).`);
    return { b, card, local: card.local || {} };
}

// Make GitHub's fields match, writing only when what the board wants changed since its last write.
async function writeFields(repo, card, want) {
    if (!want || !canWriteFields(repo)) return [];
    const st = readState(repo).prs[String(card.number)]?.v2 || {};
    const key = JSON.stringify(want);
    if (st.fieldsKey === key) return [];
    const { last, writes } = await applyFields(repo, { number: card.number, assignees: card.assignees, labels: card.labels, headSha: card.headSha }, want, st.fields || {});
    updatePr(repo, card.number, (s) => {
        s.v2 = { ...(s.v2 || {}), fields: last, fieldsKey: key, fieldsAt: nowIso(), fieldsError: null };
        if (writes.length) addHistory(s, `GitHub: ${writes.join(", ")}`);
    });
    return writes;
}

// Where each claimed review stands: note phase changes, re-check new commits once per head, sync the fields and
// the review comment on the tracking issue. With fields on, assigning yourself on github.com claims the review
// and unassigning releases it, so nothing needs the extension.
// GitHub's PR list can lag a write by a few seconds, so a read this soon after the board's own write isn't trusted.
const settleMs = () => (process.env.PR_BOARD_FIELDS_SETTLE_MS ? Number(process.env.PR_BOARD_FIELDS_SETTLE_MS) : 60_000);
let v2Syncing = false;
async function syncV2(repo) {
    const b = board(repo);
    if (!b.data || v2Syncing) return;
    v2Syncing = true;
    try { await syncV2Once(repo, b); } finally { v2Syncing = false; }
}
async function syncV2Once(repo, b) {
    const viewer = b.data.viewer;
    const fieldsOn = canWriteFields(repo);
    const claims = [], releases = [];
    for (const c of b.snapshot().cards) {
        if (c.section === "merged") continue;
        const l = c.local || {};
        if (fieldsOn && !l.v2?.claim) {
            // The first time the board sees a PR it notes who's assigned, so only a new self-assignment is a claim.
            const now = (seen(b, c, l).assignees || []).map((a) => a.toLowerCase());
            if (!l.v2?.assigneesSeen) updatePr(repo, c.number, (s) => { s.v2 = { ...(s.v2 || {}), assigneesSeen: now }; });
            else if (now.includes(viewer.toLowerCase()) && !l.v2.assigneesSeen.includes(viewer.toLowerCase()) && !c.isDraft) claims.push(c.number);
            else if (!now.includes(viewer.toLowerCase()) && l.v2.assigneesSeen.includes(viewer.toLowerCase())) updatePr(repo, c.number, (s) => { s.v2.assigneesSeen = now; });
        }
        if (fieldsOn && l.v2?.claim && Date.parse(l.v2.fieldsAt || 0) + settleMs() < (b.dataAt || 0) && l.v2.fields?.assignee
            && !(c.assignees || []).some((a) => a.toLowerCase() === l.v2.claim.by.toLowerCase())) releases.push(c.number);
    }
    for (const n of claims) await v2Claim(repo, n, null, { via: "assigned yourself on GitHub" }).catch((e) => updatePr(repo, n, (s) => note(s, `Couldn't claim after you assigned yourself: ${e.message}`)));
    for (const n of releases) await v2Release(repo, n, { via: "unassigned on GitHub" }).catch(() => {});
    for (const c of b.snapshot().cards) {
        if (!c.local?.v2?.claim) continue;
        let local = c.local;
        let view = v2.itemView(c, local, v2Ctx(b, local));
        if (local.v2.phase !== view.phase) {
            updatePr(repo, c.number, (s) => { s.v2 = { ...s.v2, phase: view.phase, phaseAt: { ...(s.v2.phaseAt || {}), [view.phase]: nowIso() } }; addHistory(s, `Agent review: ${view.stateText} · ${view.next}`); });
            local = freshLocal(readState(repo).prs[String(c.number)]);
            view = v2.itemView(c, local, v2Ctx(b, local));
            b.broadcast();
        }
        if (view.phase === "rereview" && local.agent?.status !== "running" && local.v2.recheckHead !== c.headSha) {
            updatePr(repo, c.number, (s) => { s.v2.recheckHead = c.headSha; s.agent = { status: "running", kind: "review", outcome: "Re-checking the new commits", updatedAt: nowIso() }; });
            await send(rerunReviewPrompt(c, repo, c.headSha), repo, c.number, { quiet: true }).catch(() => {});
        }
        await publishReviewComment(repo, c, local, view).catch((e) => updatePr(repo, c.number, (s) => { if (s.v2.reviewError !== e.message) note(s, `Couldn't update the review comment: ${e.message}`); s.v2.reviewError = e.message; }));
        local = freshLocal(readState(repo).prs[String(c.number)]);
        const fields = view.fields && local.v2?.reviewComment?.url && view.fields.status ? { ...view.fields, status: { ...view.fields.status, url: local.v2.reviewComment.url } } : view.fields;
        await writeFields(repo, c, fields).catch((e) => updatePr(repo, c.number, (s) => { if (s.v2.fieldsError !== e.message) note(s, `Couldn't update GitHub's fields: ${e.message}`); s.v2.fieldsError = e.message; }));
    }
}

// The review on github.com: one comment on the tracking issue, rewritten when what it says changes. If someone
// ticked a box the board hasn't applied yet, it waits for that first, so it never overwrites a tick.
async function publishReviewComment(repo, c, local, view, { released = null } = {}) {
    const priv = reg.registryFor(repo);
    const issue = readState(repo).meta.registry?.tracking?.[c.number];
    if (!priv || !issue || !local.review) return;
    const body = v2.reviewCommentBody({ repo, card: c, local, view, viewer: board(repo).data?.viewer, explainer: local.explainer?.eli5 || null, released });
    const hash = createHash("sha1").update(body).digest("hex");
    const rc = local.v2?.reviewComment;
    if (rc?.hash === hash) return;
    let id = rc?.id || null, url = rc?.url || null;
    if (id) {
        const cur = (await reg.issueComments(priv, issue)).comments.find((x) => x.id === id);
        if (cur && !rc.force && v2.tickChanges(cur.body, local.v2?.decisions || {}).length) return;
        if (!cur) id = null;
    }
    if (id) await reg.editComment(priv, id, body);
    else ({ id, url } = await reg.postComment(priv, issue, body));
    reg.forgetComments(priv, issue);
    updatePr(repo, c.number, (s) => { s.v2 = { ...(s.v2 || {}), reviewComment: { id, url, hash, at: nowIso() }, reviewError: null }; });
}

// Boxes ticked on github.com: apply them as decisions, by whoever ticked them (they need write access).
async function applyTicks(repo, priv, c, cm) {
    const l = c.local || {};
    const changes = v2.tickChanges(cm.body, l.v2?.decisions || {});
    if (!changes.length) return;
    const viewer = board(repo).data?.viewer || "";
    const who = (await reg.commentEditor(cm.nodeId).catch(() => null))?.login || null;
    if (!who || (who.toLowerCase() !== viewer.toLowerCase() && !(await reg.canWrite(priv, who)))) {
        updatePr(repo, c.number, (s) => { note(s, `Ignored a ticked box on the review comment${who ? ` by @${who}: they don't have write access to ${priv}` : ""}`); if (s.v2?.reviewComment) s.v2.reviewComment = { ...s.v2.reviewComment, hash: null, force: true }; });
        return;
    }
    for (const ch of changes) await v2Finding(repo, c.number, ch.id, ch.decision, { by: who, sync: false }).catch((e) => updatePr(repo, c.number, (s) => note(s, `Couldn't apply @${who}'s ${ch.decision} on ${ch.id}: ${e.message}`)));
    await syncV2(repo).catch(() => {});
    board(repo).broadcast();
}

// This board's comment in the private index: the reviews it claimed, re-written on change (at most every 30 s)
// and every 5 minutes as a heartbeat.
const indexState = new Map(); // priv -> { hash, at, commentId }
async function publishIndex(priv) {
    const machine = reg.machineName();
    let user = null;
    const items = [];
    for (const repo of hostedRepos().filter((r) => reg.registryFor(r) === priv)) {
        const b = board(repo);
        if (!b.data) return;
        user = b.data.viewer;
        for (const c of b.snapshot().cards) if (c.local?.v2?.claim) items.push(v2.indexEntry(repo, v2.itemView(c, c.local, v2Ctx(b, c.local)), nowIso()));
    }
    if (!user) return;
    const st = indexState.get(priv) || {};
    const hash = JSON.stringify(items.map(({ at, ...i }) => i));
    if (!items.length && !st.commentId) {
        // Nothing claimed and no comment of ours yet: write only once there's something to say. Look for an old
        // comment of ours (from before a restart) every 5 minutes, without holding back the first real write.
        if (Date.now() - (st.checked || 0) < 5 * 60_000) return;
        const idx = await reg.readIndex(priv).catch(() => null);
        const mine = idx?.boards.find((x) => x.user === user && x.machine === machine);
        if (!mine) { indexState.set(priv, { checked: Date.now() }); return; }
        st.commentId = mine.commentId;
    }
    const since = Date.now() - (st.at || 0);
    if (st.hash === hash ? since < 5 * 60_000 : since < 30_000) return;
    const body = reg.indexCommentBody({ user, machine, at: nowIso(), items });
    const issue = await reg.findIndexIssue(priv, { create: true });
    let cid = st.commentId;
    if (!cid) cid = (await reg.readIndex(priv)).boards.find((x) => x.user === user && x.machine === machine)?.commentId;
    if (cid) await reg.editComment(priv, cid, body).catch((e) => { if (/404/.test(e.message)) cid = null; else throw e; });
    if (!cid) cid = (await reg.postComment(priv, issue, body)).id;
    reg.forgetComments(priv, issue);
    indexState.set(priv, { hash, at: Date.now(), commentId: cid });
}

// Who gets "Address": the author's agent session from the tracking issue, else the author's own board.
async function authorTarget(repo, card, local) {
    const view = await registryView(repo, "pr", card.number).catch(() => null);
    const s = (view?.sessions || []).filter((x) => x.role === "author" && x.id !== local.session?.id).sort((a, b) => String(b.checkin).localeCompare(String(a.checkin)))[0];
    if (s) return { to: `session:${s.id}`, label: `${s.user}'s agent on ${s.machine}`, agent: { user: s.user, machine: s.machine, id: s.id } };
    return { to: `user:${card.author}`, label: `${card.author}'s board`, agent: null };
}
async function sendMail(repo, card, to, text, fromName) {
    const priv = reg.registryFor(repo);
    if (!priv) throw httpError(400, `${repo} has no private registry to send through.`);
    const issue = await reg.findTrackingIssue(repo, card.number, { create: true, title: card.title, url: card.url });
    noteTracking(repo, card.number, issue.number);
    const r = await reg.postComment(priv, issue.number, reg.mailboxBody(to, text, { fromName }));
    watched.set(watchKey(repo, "pr", card.number), Date.now() + 60_000);
    lastPoll.delete(watchKey(repo, "pr", card.number));
    setTimeout(() => registryTick().catch(() => {}), 500);
    return { ...r, priv, issue: issue.number };
}

async function v2Claim(repo, n, machine, { via = null } = {}) {
    const { b, card, local } = await v2Card(repo, n);
    const here = reg.machineName();
    if (machine && machine !== here) throw httpError(409, `This board runs on ${here}. To review on ${machine}, claim it from that machine.`);
    if (card.isDraft) throw httpError(409, "This PR is a draft. Claim it when it's ready for review.");
    if (local.v2?.claim) return { ok: true, already: true };
    const priv = reg.registryFor(repo);
    const tracking = priv ? await reg.findTrackingIssue(repo, n, { create: true, title: card.title, url: card.url }).catch(() => null) : null;
    if (tracking) noteTracking(repo, n, tracking.number);
    const at = nowIso();
    updatePr(repo, n, (s) => {
        s.v2 = { ...(s.v2 || {}), claim: { by: b.data.viewer, machine: here, at }, decisions: {}, phase: null, phaseAt: { reviewing: at }, trackingUrl: tracking?.url || null, decidedHead: null, recheckHead: null, authorAgent: null };
        if (!s.tracked) s.tracked = "reviewer";
        s.role = "reviewer";
        s.v2.assigneesSeen = [...new Set([...(s.v2.assigneesSeen || []), b.data.viewer.toLowerCase()])];
        addHistory(s, `You claimed the review on ${here}${via ? ` (${via})` : ""}`);
    });
    const reviewHead = local.prReview?.headSha || local.review?.headSha;
    // One full pr-review per PR; a later head needs only the blocking-only re-check, which the board runs by itself.
    if (!local.review || !(sameCommit(reviewHead, card.headSha) || sameCommit(local.deltaCheck?.headSha, card.headSha))) {
        await runCardAction({ repo, pr: n, action: "review", force: false }).catch((e) => updatePr(repo, n, (s) => note(s, `The review didn't start: ${e.message}`)));
    }
    await syncV2(repo).catch(() => {});
    b.broadcast();
    return { ok: true, machine: here };
}
async function v2Release(repo, n, { via = null } = {}) {
    const { b, card, local } = await v2Card(repo, n);
    if (!local.v2?.claim) return { ok: true, already: true };
    const writes = await writeFields(repo, card, v2.releasedFields(card, b.data.viewer, local.v2.trackingUrl)).catch((e) => { throw httpError(502, `Couldn't clear GitHub's fields: ${e.message}`); });
    // The review comment stays on the tracking issue, without the task list, saying no one has the review now.
    await publishReviewComment(repo, card, { ...local, v2: { ...local.v2, decisions: {} } }, null, { released: b.data.viewer }).catch(() => {});
    updatePr(repo, n, (s) => {
        s.v2 = { fields: s.v2.fields, fieldsKey: s.v2.fieldsKey, fieldsAt: s.v2.fieldsAt, trackingUrl: s.v2.trackingUrl, reviewComment: s.v2.reviewComment, assigneesSeen: (s.v2.assigneesSeen || []).filter((a) => a !== b.data.viewer.toLowerCase()) };
        if (s.role === "reviewer") s.role = null;
        if (s.agent?.status === "running") s.agent = null;
        addHistory(s, `You released the review${via ? ` (${via})` : ""}`);
    });
    b.broadcast();
    return { ok: true, writes };
}
async function v2Finding(repo, n, id, decision, { by = null, sync = true } = {}) {
    const { b, card, local } = await v2Card(repo, n);
    if (!local.v2?.claim) throw httpError(409, "Claim the review first.");
    const f = v2.openFindings(local.review).find((x) => x.id === id);
    if (!f) throw httpError(404, "That finding isn't in the review anymore.");
    const prev = local.v2.decisions?.[id];
    let rec = null, sent = null;
    if (decision === "address") {
        const t = await authorTarget(repo, card, local);
        sent = await sendMail(repo, card, t.to, v2.addressText(repo, card, f, b.data.viewer), `${card.author}'s agent`);
        rec = { d: "address", at: nowIso(), by: by || b.data.viewer, to: t.to, toLabel: t.label, commentId: sent.id, url: sent.url };
        updatePr(repo, n, (s) => { s.v2.authorAgent = t.agent; });
    } else if (decision === "skip") {
        rec = { d: "skip", at: nowIso(), by: by || b.data.viewer };
    } else if (decision === "undo") {
        if (prev?.d === "address" && prev.commentId) {
            // Not picked up yet: take the message back. Already delivered: tell the author's agent to drop it.
            const priv = reg.registryFor(repo);
            const issue = readState(repo).meta.registry?.tracking?.[n];
            const cm = issue ? (await reg.issueComments(priv, issue).catch(() => ({ comments: [] }))).comments.find((x) => x.id === prev.commentId) : null;
            if (cm && !cm.eyes && !cm.rocket) await reg.deleteComment(priv, prev.commentId).catch(() => {});
            else await sendMail(repo, card, prev.to, `Never mind this one: @${b.data.viewer} took back the request to address "${f.title}". Don't change anything for it.`, `${card.author}'s agent`).catch(() => {});
        }
    } else throw httpError(400, "decision must be address, skip or undo");
    updatePr(repo, n, (s) => {
        const d = { ...(s.v2.decisions || {}) };
        if (rec) d[id] = rec; else delete d[id];
        s.v2.decisions = d;
        const open = v2.openFindings(s.review).filter((x) => !d[x.id]).length;
        s.v2.decidedHead = open ? null : card.headSha;
        const who = by && by.toLowerCase() !== b.data.viewer.toLowerCase() ? `@${by}` : "You";
        const where = by ? " on GitHub" : "";
        addHistory(s, rec?.d === "address" ? `${who} sent "${f.title}" to ${rec.toLabel}${where}` : rec?.d === "skip" ? `${who} skipped "${f.title}"${where}` : `${who} undid the decision on "${f.title}"${where}`);
    });
    if (sync) { await syncV2(repo).catch(() => {}); b.broadcast(); }
    return { ok: true, sent: sent ? { url: sent.url, to: rec.toLabel } : null };
}
async function v2Message(repo, n, to, text) {
    text = String(text || "").trim();
    if (!text) throw httpError(400, "Type a message first.");
    if (text.length > MAX_MESSAGE) throw httpError(413, `Keep messages under ${MAX_MESSAGE} characters.`);
    const { b, card, local } = await v2Card(repo, n);
    // Without a private registry there's no issue to share: talk to the session directly.
    if (!reg.registryFor(repo)) {
        if (to === "author") throw httpError(400, `${repo} has no private registry, so there's no mailbox to reach the author's agent.`);
        return sendMessage({ repo, pr: n, text });
    }
    // Everything goes through the tracking issue, the same as typing it on github.com.
    const t = to === "author" ? await authorTarget(repo, card, local) : { to: `user:${b.data.viewer}`, label: "your agent" };
    const r = await sendMail(repo, card, t.to, text, to === "author" ? `${card.author}'s agent` : "your agent");
    if (to === "author") updatePr(repo, n, (s) => addMessage(s, "user", `To ${t.label}: ${text}`, `@${b.data.viewer} via ${shortRepo(r.priv)}#${r.issue}`));
    b.broadcast();
    return { ok: true, url: r.url, to: t.label };
}

// The other machines this user's boards run on, from the index (shown in the claim menu; claiming there is for later).
function machinesFrom(boards, viewer, here) {
    const mine = new Map([[here, { name: here, here: true, claimed: 0 }]]);
    for (const x of boards) if (x.user === viewer) {
        const m = mine.get(x.machine) || { name: x.machine, here: x.machine === here, claimed: 0, seen: x.at };
        m.claimed = x.items.filter((i) => i.kind === "work").length;
        mine.set(x.machine, m);
    }
    return [...mine.values()];
}
async function readIndexFor(repo) {
    const priv = reg.registryFor(repo);
    if (!priv) return [];
    return (await reg.readIndex(priv).catch(() => ({ boards: [] }))).boards;
}
function indexEntryFor(boards, repo, n, viewer, here) {
    return boards.filter((x) => !(x.user === viewer && x.machine === here)).flatMap((x) => x.items.filter((i) => i.repo.toLowerCase() === repo.toLowerCase() && i.n === n))
        .sort((a, b) => String(b.at).localeCompare(String(a.at)))[0] || null;
}

// GitHub's fields as they are now: the board's own last write wins over a snapshot read before it.
function seen(b, card, local) {
    const f = local.v2?.fields, at = Date.parse(local.v2?.fieldsAt || "");
    if (!f || !(at + settleMs() > (b.dataAt || 0))) return card;
    const states = new Set(["agent-reviewing", "ready-for-review", "needs-author-response", "agent-preparing", "agent-blocked"]);
    return { ...card, assignees: f.assignee ? [f.assignee] : (card.assignees || []).filter((a) => a !== local.v2?.claim?.by && a !== b.data?.viewer), labels: [...(card.labels || []).filter((l) => !states.has(l)), ...(f.label ? [f.label] : [])] };
}
async function v2List(repo) {
    const b = board(repo);
    if (!b.data) await b.refresh();
    const viewer = b.data?.viewer || "", here = reg.machineName();
    const boards = await readIndexFor(repo);
    const rows = b.snapshot().cards.filter((c) => c.section !== "merged").map((c) => {
        const local = c.local || {};
        if (local.v2?.claim) {
            const v = v2.itemView(c, local, v2Ctx(b, local));
            return { n: c.number, kind: v.kind, stateText: v.stateText, next: v.next, claim: { by: v.claim.by, machine: v.claim.machine, you: true }, step: v.step };
        }
        const t = v2.teammateView(seen(b, c, local), indexEntryFor(boards, repo, c.number, viewer, here), viewer);
        if (t) return { n: c.number, ...t, claim: t.claim ? { ...t.claim, you: t.claim.by === viewer } : null };
        const v = v2.itemView(c, local, v2Ctx(b, local));
        return { n: c.number, kind: v.kind, stateText: v.stateText, next: v.next, claim: null, canClaim: v.canClaim, step: -1 };
    });
    return { repo, viewer, machine: here, rows, counts: { you: rows.filter((r) => r.kind === "you").length, work: rows.filter((r) => r.kind === "work").length, open: rows.filter((r) => r.kind === "open").length }, fieldsOn: canWriteFields(repo) };
}

async function v2Item(repo, n) {
    const { b, card, local } = await v2Card(repo, n);
    const viewer = b.data.viewer, here = reg.machineName();
    const reg2 = await registryView(repo, "pr", n).catch(() => null);
    const boards = await readIndexFor(repo);
    let view = v2.itemView(card, local, v2Ctx(b, local));
    if (!view.claimed) {
        const t = v2.teammateView(seen(b, card, local), indexEntryFor(boards, repo, n, viewer, here), viewer);
        if (t) view = { ...view, ...t, claimed: true, mine: false, teammate: true, callout: { tone: "neutral", title: t.claim ? `${t.claim.by === viewer ? "You" : t.claim.by} ${t.claim.by === viewer ? "claimed" : "has"} this review${t.claim.machine ? ` on ${t.claim.machine}` : ""}` : t.stateText, text: t.next || "", action: t.claim?.by === viewer ? null : "message" } };
    }
    const review = local.review ? withLinks(local.review, card.url) : null;
    const dec = local.v2?.decisions || {};
    // The Agent tab's log: what happened (history) and what was said (the thread), without the board's own
    // auto-run bookkeeping or the same line written twice.
    const thread = (local.thread || []).filter((m) => m.role !== "system").slice(-20).map((m) => ({ kind: "msg", role: m.role, text: m.text.length > 1500 ? `${m.text.slice(0, 1500)}…` : m.text, at: m.at, from: m.from || null }));
    const history = (local.history || []).filter((h) => !/^Auto ·|^You asked for an agent review$|^Structured review ready/.test(h.text)).slice(-30).map((h) => ({ kind: "event", text: h.text.replace(/^undefined: /, ""), at: h.at }));
    const merged = [...history, ...thread].sort((a, b) => String(a.at).localeCompare(String(b.at))).filter((x, i, all) => !(i && all[i - 1].text === x.text));
    return {
        repo, viewer, machine: here, fieldsOn: canWriteFields(repo), view,
        agent: { status: local.agent?.status || null, outcome: local.agent?.outcome || null, session: local.session || null, busy: local.sync?.activity === "busy" },
        review: review && {
            verdict: review.verdict || null, risk: review.risk || null, summary: review.summary || "", headSha: local.prReview?.headSha || review.headSha || null, reviewedAt: local.reviewSetAt || null,
            eli5: local.explainer?.eli5 || "", whatChanged: local.whatChanged?.text || "", components: (review.components || []).map((c) => ({ name: c.name, role: c.role || "" })),
            findings: (review.findings || []).map((f) => ({ id: f.id, title: f.title, category: f.category, severity: f.severity, blocking: isBlockingFinding(f), status: f.status || "open", description: f.description || "", recommendation: f.recommendation || "", files: f.files || [], diagramRefs: f.diagramRefs || [], decision: dec[f.id] ? { d: dec[f.id].d, at: dec[f.id].at, to: dec[f.id].toLabel || null, url: dec[f.id].url || null } : null })),
            diagrams: (review.diagrams || []).filter((d) => d.kind !== "sequence").map((d) => ({ id: d.id, title: d.title, description: d.description || "", groups: d.groups || [], nodes: d.nodes || [], edges: d.edges || [] })),
        },
        sessions: reg2?.sessions || [], messages: reg2?.messages || [], trackingUrl: reg2?.issue?.url || local.v2?.trackingUrl || null, reviewCommentUrl: local.v2?.reviewComment?.url || null,
        log: merged.slice(-40),
        machines: machinesFrom(boards, viewer, here),
    };
}

// The browser panel finds the board through this file: { port, token, pid, repos }.
const endpointFile = () => join(process.env.PR_BOARD_ENDPOINT_DIR || join(process.env.LOCALAPPDATA || join(homedir(), "AppData", "Local"), "pr-board"), "endpoint.json");
function writeEndpoint() {
    if (!serverEntry) return;
    try {
        mkdir(dirname(endpointFile()), { recursive: true });
        writeFile(endpointFile(), JSON.stringify({ port: serverEntry.port, token: TOKEN, pid: process.pid, repos: hostedRepos(), at: nowIso() }, null, 2));
    } catch { /* best effort */ }
}
function removeEndpoint() {
    try { if (JSON.parse(readFileSync(endpointFile(), "utf8")).pid === process.pid) unlinkSync(endpointFile()); } catch { /* not ours, or gone */ }
}

// ---- Loopback server (one for the whole extension) -------------------------

let serverEntry = null;
const instances = new Map(); // instanceId → [repo, …] (one board can show several repos)
const hostsBoard = (repo) => [...instances.values()].some((rs) => rs.includes(repo));
const hostedRepos = () => [...new Set([...instances.values()].flat())];

function readBody(req) {
    return new Promise((resolve, reject) => {
        let body = "";
        req.on("data", (c) => {
            body += c;
            if (body.length > 64 * 1024) reject(httpError(413, "Body too large"));
        });
        req.on("end", () => {
            try { resolve(body ? JSON.parse(body) : {}); } catch { reject(httpError(400, "Invalid JSON")); }
        });
        req.on("error", reject);
    });
}

function checkRepo(r) {
    if (!r || !REPO_RE.test(r)) throw httpError(400, "Missing or invalid repo");
    return r;
}
// The browser extension asks about whatever repo page it's on; only answer for repos an open board shows,
// in the board's own spelling (GitHub URLs aren't case-sensitive).
function hostedRepo(r) {
    checkRepo(r);
    const hit = hostedRepos().find((x) => x.toLowerCase() === r.toLowerCase());
    if (!hit) throw httpError(404, `The board doesn't show ${r}.`);
    return hit;
}

async function handle(req, res) {
    const url = new URL(req.url, "http://127.0.0.1");
    const json = (status, obj) => {
        res.writeHead(status, { "Content-Type": "application/json; charset=utf-8", "Cache-Control": "no-store" });
        res.end(JSON.stringify(obj));
    };

    if (url.pathname.startsWith("/api/v2/")) {
        // The browser extension's API. Reads carry private review data, so they need the token too.
        if (req.headers["x-pr-board-token"] !== TOKEN) return json(403, { error: "Forbidden" });
        if (req.method === "GET") {
            const repo = hostedRepo(url.searchParams.get("repo"));
            if (url.pathname === "/api/v2/list") return json(200, await v2List(repo));
            const n = Number(url.searchParams.get("n"));
            if (!Number.isInteger(n) || n <= 0) throw httpError(400, "Invalid number");
            if (url.pathname === "/api/v2/item") {
                watched.set(watchKey(repo, "pr", n), Date.now() + 45_000);
                return json(200, await v2Item(repo, n));
            }
        } else if (req.method === "POST") {
            const body = await readBody(req);
            const repo = hostedRepo(body.repo);
            const n = Number(body.n);
            if (!Number.isInteger(n) || n <= 0) throw httpError(400, "Invalid number");
            if (url.pathname === "/api/v2/claim") return json(200, await v2Claim(repo, n, body.machine ? String(body.machine) : null));
            if (url.pathname === "/api/v2/release") return json(200, await v2Release(repo, n));
            if (url.pathname === "/api/v2/finding") return json(200, await v2Finding(repo, n, String(body.id || ""), String(body.decision || "")));
            if (url.pathname === "/api/v2/message") return json(200, await v2Message(repo, n, body.to === "author" ? "author" : "self", body.text));
        }
        return json(404, { error: "Not found" });
    }
    if (req.method === "GET" && url.pathname === "/") {
        res.writeHead(200, { "Content-Type": "text/html; charset=utf-8", "Cache-Control": "no-store" });
        return res.end(readFileSync(join(HERE, "ui.html"), "utf8"));
    }
    if (req.method === "GET" && url.pathname === "/diagram.js") {
        res.writeHead(200, { "Content-Type": "text/javascript; charset=utf-8", "Cache-Control": "no-store" });
        return res.end(readFileSync(join(HERE, "diagram.js"), "utf8"));
    }
    if (req.method === "GET" && url.pathname === "/api/review") {
        const repo = checkRepo(url.searchParams.get("repo"));
        const pr = Number(url.searchParams.get("pr"));
        const local = readState(repo).prs[String(pr)] || {};
        if (!local.review) return json(200, { review: null });
        return json(200, { review: withLinks(local.review, `https://github.com/${repo}/pull/${pr}`), triage: local.triage || {}, explanations: local.explanations || {}, explaining: local.explaining || {}, reviewedAt: local.reviewSetAt || null });
    }
    if (req.method === "GET" && url.pathname === "/api/registry") {
        const repo = checkRepo(url.searchParams.get("repo"));
        const n = Number(url.searchParams.get("pr"));
        if (!Number.isInteger(n) || n <= 0) return json(400, { error: "Invalid number" });
        try { return json(200, await registryView(repo, url.searchParams.get("kind") === "issue" ? "issue" : "pr", n)); }
        catch (e) { return json(200, { configured: true, priv: reg.registryFor(repo), issue: null, sessions: [], messages: [], error: `Couldn't read the registry: ${e.message}` }); }
    }
    if (req.method === "GET" && url.pathname === "/events") {
        const b = board(checkRepo(url.searchParams.get("repo")));
        if (!b.data && !b.inflight) b.refresh();
        res.writeHead(200, { "Content-Type": "text/event-stream", "Cache-Control": "no-store", Connection: "keep-alive" });
        res.write(`event: board\ndata: ${JSON.stringify(b.snapshot())}\n\n`);
        b.addClient(res);
        const ping = setInterval(() => res.write(": ping\n\n"), 25_000);
        req.on("close", () => { clearInterval(ping); b.removeClient(res); });
        b.refresh();
        return;
    }
    if (req.method === "GET" && url.pathname === "/api/changes") {
        const repo = checkRepo(url.searchParams.get("repo"));
        const pr = Number(url.searchParams.get("pr"));
        if (!Number.isInteger(pr) || pr <= 0) throw httpError(400, "Invalid PR number");
        const b = board(repo);
        if (!b.data) await b.refresh();
        const local = readState(repo).prs[String(pr)] || {};
        try { return json(200, await fetchChangesSince(repo, pr, b.data.viewer, local.prReview?.headSha)); }
        catch (e) { throw httpError(502, e.message); }
    }
    if (req.method === "GET" && url.pathname === "/api/detail") {
        const repo = checkRepo(url.searchParams.get("repo"));
        const pr = Number(url.searchParams.get("pr"));
        if (!Number.isInteger(pr) || pr <= 0) throw httpError(400, "Invalid PR number");
        return json(200, await prDetail(repo, pr));
    }
    if (req.method === "GET" && url.pathname === "/api/branch") {
        const repo = checkRepo(url.searchParams.get("repo"));
        const n = Number(url.searchParams.get("issue"));
        if (!Number.isInteger(n) || n <= 0) throw httpError(400, "Invalid issue number");
        return json(200, await branchView(repo, n, url.searchParams.get("force") === "1"));
    }
    if (req.method === "GET" && url.pathname === "/api/pr-files") {
        const repo = checkRepo(url.searchParams.get("repo"));
        const n = Number(url.searchParams.get("pr"));
        if (!Number.isInteger(n) || n <= 0) throw httpError(400, "Invalid PR number");
        const b = board(repo);
        if (!b.data) await b.refresh();
        return json(200, await cached(codeCache, `${repo}#pr${n}@${b.card(n)?.headSha || ""}`, 10 * 60_000, url.searchParams.get("force") === "1", () => fetchPrFiles(repo, n)));
    }
    if (req.method === "GET" && url.pathname === "/api/code-refs") {
        const repo = checkRepo(url.searchParams.get("repo"));
        const n = Number(url.searchParams.get("issue"));
        if (!Number.isInteger(n) || n <= 0) throw httpError(400, "Invalid issue number");
        const b = board(repo);
        if (!b.data) await b.refresh();
        const it = b.issueCard(n);
        const prs = (it?.prs || []).map((p) => p.number);
        return json(200, await cached(codeCache, `${repo}#issue${n}@${it?.updatedAt || ""}`, 5 * 60_000, url.searchParams.get("force") === "1", () => fetchCodeRefs(repo, n, { prs, branch: b.data.defaultBranch || "main" })));
    }
    if (req.method === "GET" && url.pathname === "/api/github") {
        const repo = checkRepo(url.searchParams.get("repo"));
        const n = Number(url.searchParams.get("n"));
        const kind = url.searchParams.get("kind") === "issue" ? "issue" : "pr";
        if (!Number.isInteger(n) || n <= 0) throw httpError(400, "Invalid number");
        return json(200, await githubView(repo, kind, n, url.searchParams.get("force") === "1"));
    }
    if (req.method === "GET" && url.pathname === "/api/media") {
        const repo = checkRepo(url.searchParams.get("repo"));
        const pr = Number(url.searchParams.get("pr"));
        if (!Number.isInteger(pr) || pr <= 0) throw httpError(400, "Invalid PR number");
        return serveMedia(req, res, repo, pr, url.searchParams.get("f"));
    }
    if (req.method === "GET" && url.pathname === "/api/try") {
        const repo = checkRepo(url.searchParams.get("repo"));
        const pr = Number(url.searchParams.get("pr"));
        const b = board(repo);
        if (!b.data) await b.refresh();
        const card = b.card(pr);
        if (!card) throw httpError(404, `PR #${pr} isn't on the board.`);
        return json(200, { ...(await tryStatus(repo, card.headSha)), terminal: tryTerminals.get(`${repo}#${pr}`) || null });
    }
    if (req.method === "GET" && url.pathname === "/api/merge-info") {
        const repo = checkRepo(url.searchParams.get("repo"));
        const n = Number(url.searchParams.get("n"));
        if (!Number.isInteger(n) || n <= 0) throw httpError(400, "Invalid number");
        try { return json(200, await fetchMergeInfo(repo, n)); } catch (e) { throw httpError(502, e.message); }
    }
    if (req.method === "GET" && url.pathname === "/api/draft") {
        const repo = checkRepo(url.searchParams.get("repo"));
        const draft = readState(repo).prs[String(Number(url.searchParams.get("pr")))]?.draft;
        // Only ever serve the path an agent attached via pr_board_attach_draft.
        if (!draft?.path || !existsSync(draft.path)) return json(404, { error: "Draft file not found" });
        if (statSync(draft.path).size > 512 * 1024) return json(413, { error: "Draft is too large to preview" });
        return json(200, { path: draft.path, text: readFileSync(draft.path, "utf8") });
    }
    if (req.method === "POST") {
        // A custom header forces a CORS preflight, which this server never approves,
        // so other local web pages can't trigger agent actions.
        if (req.headers["x-pr-board-token"] !== TOKEN) return json(403, { error: "Forbidden" });
        const body = await readBody(req);
        const repo = checkRepo(body.repo);
        if (url.pathname === "/api/watch") {
            const n = Number(body.pr);
            if (!Number.isInteger(n) || n <= 0) throw httpError(400, "Invalid number");
            watched.set(watchKey(repo, body.kind === "issue" ? "issue" : "pr", n), Date.now() + 45_000);
            return json(200, { ok: true });
        }
        if (url.pathname === "/api/mailbox-send") {
            const n = Number(body.pr), kind = body.kind === "issue" ? "issue" : "pr";
            const to = String(body.to || ""), text = String(body.text || "").trim();
            const priv = reg.registryFor(repo);
            if (!priv) throw httpError(400, `${repo} has no private registry.`);
            if (!Number.isInteger(n) || n <= 0 || !/^[\w.-]{2,100}$/.test(to)) throw httpError(400, "Invalid item or session");
            if (!text) throw httpError(400, "Type a message first.");
            if (text.length > MAX_MESSAGE) throw httpError(413, `Keep messages under ${MAX_MESSAGE} characters.`);
            const b = board(repo);
            if (!b.data) await b.refresh();
            const card = b.item(kind, n);
            const issue = await reg.findTrackingIssue(repo, n, { create: true, title: card?.title || "", url: card?.url || "" });
            noteTracking(repo, n, issue.number);
            const name = (await registryView(repo, kind, n).catch(() => null))?.sessions?.find((s) => s.id === to)?.name || null;
            const r = await reg.postComment(priv, issue.number, reg.mailboxBody(`session:${to}`, text, { fromName: name ? `\`${name}\`` : `session \`${to.slice(0, 8)}\`` }));
            const where = `${shortRepo(priv)}#${issue.number}`;
            updateItem(repo, kind, n, (s) => note(s, `You messaged ${name ? `"${name}"` : `session ${to.slice(0, 8)}`} via ${where}`));
            watched.set(watchKey(repo, kind, n), Date.now() + 60_000);
            lastPoll.delete(watchKey(repo, kind, n));
            b.broadcast();
            setTimeout(() => registryTick().catch(() => {}), 500);
            return json(200, { ok: true, url: r.url, where });
        }
        if (url.pathname === "/api/sync") {
            return json(200, await requestSync(repo));
        }
        if (url.pathname === "/api/summarize-all") {
            return json(200, await summarizeAll(repo));
        }
        if (url.pathname === "/api/refresh") {
            await board(repo).refresh({ force: true });
            return json(200, { ok: true });
        }
        if (url.pathname === "/api/message") {
            const pr = Number(body.pr);
            if (!Number.isInteger(pr) || pr <= 0) throw httpError(400, "Invalid PR number");
            return json(200, await sendMessage({ repo, pr, text: body.text, kind: body.kind === "issue" ? "issue" : "pr" }));
        }
        if (url.pathname === "/api/seen") {
            if (body.all) {
                updateMeta(repo, (m) => { m.readBaseline = nowIso(); });
            } else {
                const pr = Number(body.pr);
                if (!Number.isInteger(pr) || pr <= 0) throw httpError(400, "Invalid number");
                updateItem(repo, body.kind === "issue" ? "issue" : "pr", pr, (s) => { s.lastSeenAt = nowIso(); });
            }
            board(repo).broadcast();
            return json(200, { ok: true });
        }
        if (url.pathname === "/api/action") {
            const pr = Number(body.pr);
            if (!Number.isInteger(pr) || pr <= 0) throw httpError(400, "Invalid PR number");
            return json(200, await runCardAction({ repo, pr, action: String(body.action), event: body.event, force: !!body.force, extra: { enable: body.enable, mergePr: !!body.mergePr, answer: body.answer, findingId: body.findingId, key: body.key, until: body.until, choice: body.choice, what: body.what, comment: body.comment, id: body.id, draft: body.draft, head: body.head, who: body.who, issue: body.issue, kind: body.kind === "issue" ? "issue" : "pr" } }));
        }
        if (url.pathname === "/api/triage") {
            const pr = Number(body.pr);
            const id = String(body.findingId || "");
            if (!Number.isInteger(pr) || pr <= 0 || !id) throw httpError(400, "Invalid PR or finding");
            const decision = body.decision === undefined ? undefined : ["post", "ignore", "undecided"].includes(body.decision) ? body.decision : null;
            if (decision === null) throw httpError(400, "decision must be post, ignore or undecided");
            updatePr(repo, pr, (s) => {
                s.triage = s.triage || {};
                const cur = s.triage[id] || {};
                s.triage[id] = { ...cur, ...(decision !== undefined ? { decision } : {}), ...(body.note !== undefined ? { note: String(body.note).slice(0, 2000) } : {}), at: nowIso() };
            });
            board(repo).broadcast();
            return json(200, { ok: true });
        }
        if (url.pathname === "/api/settings") {
            const b = board(repo);
            const settings = updateMeta(repo, (m) => { m.auto ??= {}; m.auto.settings = normalizeSettings(body.settings || {}, m.auto.settings); }).auto.settings;
            b.broadcast();
            b.autoTick().catch(() => {});
            return json(200, { ok: true, settings });
        }
        if (url.pathname === "/api/auto") {
            // The user's Run now or Skip on a queued run. Run now ignores pause, waits and limits: it's a click.
            const b = board(repo);
            if (!b.data) await b.refresh();
            const snap = b.snapshot();
            const job = (snap.auto?.queue || []).find((q) => q.key === String(body.key || ""));
            if (!job) throw httpError(404, "That run isn't in the queue any more. Press Refresh.");
            if (body.op === "skip") {
                updateItem(repo, job.kind, job.number, (s) => { s.auto ??= {}; s.auto.done = { ...(s.auto.done || {}), [job.key]: "skipped" }; addHistory(s, `Auto · you skipped: ${job.reason}`); });
                updateMeta(repo, (m) => { m.auto ??= {}; m.auto.log = [...(m.auto.log || []), { at: nowIso(), kind: job.kind, number: job.number, layer: job.layer, key: job.key, reason: job.reason, by: "user", skipped: true }].slice(-50); });
                b.broadcast();
                return json(200, { ok: true });
            }
            if (body.op !== "run") throw httpError(400, "op must be run or skip");
            const full = candidatesFor(b, job.key);
            if (!full) throw httpError(404, "That run isn't due any more. Press Refresh.");
            await b.startRun(full, snap, "send", "user");
            b.broadcast();
            return json(200, { ok: true });
        }
        if (url.pathname === "/api/try") {
            const pr = Number(body.pr);
            if (!Number.isInteger(pr) || pr <= 0) throw httpError(400, "Invalid PR number");
            return json(200, await tryAction(repo, pr, String(body.op || ""), body));
        }
        if (url.pathname === "/api/merge" || url.pathname === "/api/merge-cancel") {
            const pr = Number(body.pr);
            if (!Number.isInteger(pr) || pr <= 0) throw httpError(400, "Invalid PR number");
            return json(200, await mergeAction(repo, pr, url.pathname === "/api/merge" ? "merge" : "cancel", body));
        }
        if (url.pathname === "/api/review-preview") {
            const pr = Number(body.pr);
            const local = readState(repo).prs[String(pr)] || {};
            if (!local.review) throw httpError(404, "No structured review yet.");
            if (!POST_EVENTS.has(body.event)) throw httpError(400, "Pick Approve, Request changes, or Comment.");
            return json(200, await composeChecked(repo, pr, local, body.event, board(repo).card(pr)?.headSha));
        }
    }
    json(404, { error: "Not found" });
}

async function ensureServer() {
    if (serverEntry) return serverEntry;
    const server = createServer((req, res) => {
        handle(req, res).catch((e) => {
            if (res.headersSent) return res.end();
            res.writeHead(e.status || 500, { "Content-Type": "application/json; charset=utf-8" });
            res.end(JSON.stringify({ error: e.message }));
        });
    });
    await new Promise((resolve) => server.listen(0, "127.0.0.1", resolve));
    serverEntry = { server, port: server.address().port };
    writeEndpoint();
    return serverEntry;
}

// ---- Agent tools --------------------------------------------------------------

// Issues the board hasn't fetched yet need a GitHub read before they can show.
function refreshIfNewIssues(repo, updated) {
    const b = board(repo);
    const known = new Set((b.issues || []).map((i) => i.number));
    const fresh = updated.filter((u) => typeof u === "string").map((u) => Number(u.replace(/\D/g, ""))).filter((n) => !known.has(n));
    if (fresh.length) { b.fetchedAt = 0; b.refresh(); }
}

// A tool call names either a PR (pr) or an issue (issue).
function target(args) {
    const issue = Number(args.issue), pr = Number(args.pr);
    if (Number.isInteger(issue) && issue > 0) return ["issue", issue];
    if (Number.isInteger(pr) && pr > 0) return ["pr", pr];
    throw new Error("Pass pr (a PR number) or issue (an issue number).");
}

const repoProp = { type: "string", description: "GitHub repo as owner/name. Defaults to the current repo." };
const prProp = { type: "number", description: "Pull request number." };

function summarizeCard(c) {
    return {
        pr: c.number,
        title: c.title,
        group: c.group,
        waitingOn: c.waitingOn,
        ci: c.ci?.text,
        session: c.local?.session || null,
        agent: c.local?.agent || null,
        draft: c.local?.draft || null,
        awaitingReply: !!c.local?.pending,
        section: c.section,
        review: c.review,
        sync: c.local?.sync || null,
        monitorPending: c.local?.monitorPending || null,
        summary: c.local?.summary || null,
        thread: (c.local?.thread || []).slice(-5).map((m) => ({ role: m.role, from: m.from, text: m.text.slice(0, 300), at: m.at })),
    };
}

const STATUS_WORDS = {
    running: "Agent working",
    waiting: "Agent needs your input",
    waiting_on_others: "Waiting on someone else",
    posted: "Review posted",
    done: "Done",
    failed: "Agent failed",
};

function loadReviewArg(args) {
    if (args.review && typeof args.review === "object") return structuredClone(args.review);
    if (args.path) {
        if (!isAbsolute(args.path) || !existsSync(args.path)) throw new Error(`Review file not found: ${args.path}`);
        return JSON.parse(readFileSync(args.path, "utf8"));
    }
    throw new Error("Pass review (an object) or path (an absolute path to a JSON file).");
}

// Full SHAs the board knows for a PR (its head, and the commits a review of the head counts for), to expand a
// short SHA a session wrote.
function knownShas(repo, pr) {
    const b = board(repo);
    const p = b.data?.open?.find((x) => x.number === pr);
    return [p?.headRefOid, ...(b.ready.get(pr)?.raw?.reviewShas || [])].filter(Boolean);
}

function storeReview(repo, pr, review, { replace }) {
    let warnings = [];
    const head = board(repo).card(pr)?.headSha || null;
    const known = [head, ...knownShas(repo, pr)];
    updatePr(repo, pr, (s) => {
        // Findings may use top-level file/line/endLine (or "path:12-20") instead of files[]; convert them.
        if (Array.isArray(review.findings)) review.findings = review.findings.map((f) => adaptFinding(f, "", { partial: !replace })).filter(Boolean);
        const next = replace ? review : mergeReview(s.review || {}, review);
        warnings = normalizeReview(next);
        warnings.push(...ingestMedia(repo, pr, next));
        next.headSha = fullSha(next.headSha, known) || head;
        s.review = next;
        s.reviewSetAt = nowIso();
        s.prReview = { ...(s.prReview || {}), result: s.prReview?.result === "posted" ? "posted" : "drafted", at: nowIso(), draftedAt: nowIso(), headSha: next.headSha };
        if (replace) note(s, `Structured review ready: ${next.findings.length} finding(s), ${next.diagrams.length} diagram(s)`);
        if (next.summary && !s.summary) s.summary = { text: next.summary.replace(/\s+/g, " ").replace(/[*_`#>]/g, "").slice(0, 139), nextSteps: [], risk: next.risk || null, at: nowIso() };
        if (s.agent?.kind === "review" && s.agent.status === "running") s.agent = { status: "draft_ready", kind: "review", outcome: `Review ready: ${next.findings.length} finding(s) to triage`, updatedAt: nowIso() };
    });
    board(repo).broadcast();
    return warnings;
}

// The review tools (review_guide, set_review, update_review, add_findings) are adapted from angelser's
// pr-arch-review, https://gist.github.com/angelser/01c49ffdd3296f58b25d78194bfe1ebe
const tools = [
    {
        name: "pr_board_review_guide",
        description: "Read first before filling a PR board structured review: the workflow, plain-words rules, diagram conventions and the review schema used by pr_board_set_review.",
        parameters: { type: "object", properties: {} },
        handler: async () => ({ guide: GUIDE, schema: REVIEW_SCHEMA }),
    },
    {
        name: "pr_board_set_review",
        description: "Set (replace) the structured review for a PR on the PR board: summary, verdict, risk, functionality, components (changes by system), changedFiles (changes by file), diagrams and findings. Pass review as an object, or path to a JSON file with the same shape. The user's Post/Ignore choices survive when finding ids stay the same. Call pr_board_review_guide first.",
        parameters: { type: "object", properties: { repo: repoProp, pr: prProp, review: REVIEW_SCHEMA, path: { type: "string", description: "Absolute path to a JSON file holding the review, instead of review." } }, required: ["pr"] },
        handler: async (args) => {
            const repo = await resolveRepo(args.repo);
            // Also takes the shapes pr-review sessions write (rounds, finalHeadSha, file:line); the notes say what was converted or is missing.
            const { review, notes } = adaptReview(loadReviewArg(args));
            const warnings = [...notes, ...storeReview(repo, Number(args.pr), review, { replace: true })];
            return { ok: true, repo, pr: args.pr, warnings };
        },
    },
    {
        name: "pr_board_update_review",
        description: "Merge a partial structured review into a PR's review on the PR board (objects merge, id'd arrays merge by id). Use for big PRs, section by section.",
        parameters: { type: "object", properties: { repo: repoProp, pr: prProp, patch: REVIEW_SCHEMA }, required: ["pr", "patch"] },
        handler: async (args) => {
            const repo = await resolveRepo(args.repo);
            const warnings = storeReview(repo, Number(args.pr), structuredClone(args.patch || {}), { replace: false });
            return { ok: true, repo, pr: args.pr, warnings };
        },
    },
    {
        name: "pr_board_add_findings",
        description: "Add or update findings in a PR's structured review on the PR board (merged by id).",
        parameters: { type: "object", properties: { repo: repoProp, pr: prProp, findings: REVIEW_SCHEMA.properties.findings }, required: ["pr", "findings"] },
        handler: async (args) => {
            const repo = await resolveRepo(args.repo);
            const warnings = storeReview(repo, Number(args.pr), { findings: structuredClone(args.findings || []) }, { replace: false });
            return { ok: true, repo, pr: args.pr, warnings };
        },
    },
    {
        name: "pr_board_set_explanation",
        description: "Put a plain-words explanation under a finding on the PR board, after the board asked you to explain it.",
        parameters: { type: "object", properties: { repo: repoProp, pr: prProp, findingId: { type: "string" }, text: { type: "string", description: "Short Markdown." } }, required: ["pr", "findingId", "text"] },
        handler: async (args) => {
            const repo = await resolveRepo(args.repo);
            updatePr(repo, Number(args.pr), (s) => {
                s.explanations = { ...(s.explanations || {}), [args.findingId]: { text: String(args.text).slice(0, 6000), at: nowIso() } };
                if (s.explaining) delete s.explaining[args.findingId];
            });
            board(repo).broadcast();
            return { ok: true };
        },
    },
    {
        name: "pr_board_sync_sessions",
        description: "Tell the PR board about the sessions working on or reviewing PRs: activity, a pending question (awaiting input), Agent merge (monitoring) state, and when pr-review ran. Call it after a PR board Sync request, after turning monitoring on or off, and whenever a linked session's state changes. Omit fields you can't determine.",
        parameters: {
            type: "object",
            properties: {
                repo: repoProp,
                sessions: {
                    type: "array",
                    items: {
                        type: "object",
                        properties: {
                            pr: prProp,
                            issue: { type: "number", description: "Issue number, for an issue with no PR yet. Use instead of pr." },
                            status: { type: "string", description: "One plain line about where it is, shown on the row, e.g. 'Waiting on the reporter to rerun the installed winapp'." },
                            untrack: { type: "boolean", description: "true = unlink this PR or issue from its session here and clear its synced state (an issue then leaves 'Issues in progress' unless it's assigned to the user)." },
                            branch: { type: "string", description: "For an issue: the linked session's git branch. The board finds the issue's PR from it." },
                            linkedPr: { type: "number", description: "For an issue: the PR that fixes it, if GitHub doesn't already link them." },
                            sessionId: { type: "string" },
                            name: { type: "string" },
                            role: { type: "string", enum: ["author", "reviewer"], description: "author = working on the PR; reviewer = reviewing it." },
                            activity: { type: "string", enum: ["busy", "idle", "unknown"] },
                            awaitingInput: {
                                type: ["object", "null"],
                                properties: { requestId: { type: "string" }, question: { type: "string" }, choices: { type: "array", items: { type: "string" } } },
                                required: ["requestId", "question"],
                            },
                            agentMerge: {
                                type: ["object", "null"],
                                properties: { enabled: { type: "boolean" }, actions: { type: "array", items: { type: "string" } } },
                                required: ["enabled"],
                            },
                            prReview: {
                                type: ["object", "null"],
                                properties: { ranAt: { type: "string" }, headSha: { type: "string" }, result: { type: "string", enum: ["drafted", "posted"] }, outcome: { type: "string", description: "One short line, e.g. \"clean\" or \"2 findings fixed, 1 declined\"." }, event: { type: "string", enum: ["approve", "request_changes", "comment"] }, scope: { type: "string", enum: ["full", "delta"], description: "full (default) = a full pr-review. delta = a blocking-only check of the commits since the full review (did the fixes work, did anything new break); it doesn't replace the full review." }, blocking: { type: "number", description: "scope delta: blocking problems still open after the check (0 = clean)." } },
                                required: ["ranAt"],
                            },
                        },
                    },
                },
            },
            required: ["sessions"],
        },
        handler: async (args) => {
            const repo = await resolveRepo(args.repo);
            const at = nowIso();
            const updated = [];
            for (const e of Array.isArray(args.sessions) ? args.sessions : []) {
                let kind, n;
                try { [kind, n] = target(e); } catch { continue; }
                if (e.untrack) {
                    updateItem(repo, kind, n, (s) => { s.session = null; s.sync = null; s.status = null; s.tracked = false; s.role = null; addHistory(s, "Unlinked by the agent"); });
                    updated.push(kind === "issue" ? `issue #${n}` : n);
                    continue;
                }
                const known = kind === "pr" && e.prReview?.headSha ? knownShas(repo, n) : [];
                updateItem(repo, kind, n, (s) => {
                    if (e.status !== undefined) s.status = e.status ? String(e.status).slice(0, 200) : null;
                    if (e.sessionId) s.session = { id: String(e.sessionId), name: e.name ? String(e.name).slice(0, 120) : s.session?.name || null, linkedAt: s.session?.linkedAt || at };
                    if (e.role === "author" || e.role === "reviewer") s.role = e.role;
                    if (kind === "issue" && e.branch) s.branch = String(e.branch).slice(0, 200);
                    if (kind === "issue" && Number.isInteger(e.linkedPr) && e.linkedPr > 0) s.linkedPr = e.linkedPr;
                    const input = e.awaitingInput?.requestId ? { requestId: String(e.awaitingInput.requestId), question: String(e.awaitingInput.question || "").slice(0, 2000), choices: (e.awaitingInput.choices || []).map((x) => String(x).slice(0, 200)).slice(0, 8) } : null;
                    s.sync = {
                        activity: ["busy", "idle", "unknown"].includes(e.activity) ? e.activity : (s.sync?.activity || "unknown"),
                        awaitingInput: e.awaitingInput === undefined ? (s.sync?.awaitingInput || null) : input,
                        agentMerge: e.agentMerge === undefined ? (s.sync?.agentMerge ?? null) : (e.agentMerge ? { enabled: !!e.agentMerge.enabled, actions: (e.agentMerge.actions || []).map(String) } : null),
                        at,
                    };
                    if (e.agentMerge !== undefined) s.monitorPending = null;
                    if (!input || s.answered?.requestId !== input.requestId) s.answered = null;
                    if (input && s.dismissed && s.dismissed !== input.requestId) s.dismissed = null;
                    if (e.prReview?.ranAt && e.prReview.scope === "delta") s.deltaCheck = { headSha: fullSha(e.prReview.headSha, known) || null, at: e.prReview.ranAt, blocking: Math.max(0, Number(e.prReview.blocking) || 0), outcome: e.prReview.outcome ? String(e.prReview.outcome).slice(0, 160) : null };
                    else if (e.prReview?.ranAt) s.prReview = { ...(s.prReview || {}), result: e.prReview.result || s.prReview?.result || "drafted", at: e.prReview.ranAt, headSha: fullSha(e.prReview.headSha, known) || s.prReview?.headSha || null, event: e.prReview.event || s.prReview?.event || null, outcome: e.prReview.outcome ? String(e.prReview.outcome).slice(0, 160) : s.prReview?.outcome || null, ...(e.prReview.result === "posted" ? { postedAt: e.prReview.ranAt } : { draftedAt: s.prReview?.draftedAt || e.prReview.ranAt }) };
                });
                updated.push(kind === "issue" ? `issue #${n}` : n);
            }
            updateMeta(repo, (m) => { m.syncedAt = at; });
            refreshIfNewIssues(repo, updated);
            if ((Array.isArray(args.sessions) ? args.sessions : []).some((e) => e.branch || e.linkedPr)) { const b = board(repo); b.fetchedAt = 0; b.refresh(); }
            board(repo).broadcast();
            return { ok: true, repo, updated };
        },
    },
    {
        name: "pr_board_set_summary",
        description: "Set a PR's plain-words summary on the PR board, shown in the inbox row and the PR's Overview. Write it for a product manager: what changes for the person using the product, not how the code does it.",
        parameters: {
            type: "object",
            properties: {
                repo: repoProp,
                pr: prProp,
                summary: { type: "string", description: "One sentence, at most 140 characters, e.g. 'Adds `winapp ask` so you can ask a WinUI question and get answers from samples and Microsoft Learn.'" },
                nextSteps: { type: "array", items: { type: "string" }, description: "1 to 3 short steps, each starting with who acts, e.g. 'You: review the new help text'." },
                risk: { type: "string", enum: ["low", "medium", "high"], description: "low = small, tested, easy to undo; medium = shared behavior or thin tests; high = could break users, a release, or security." },
            },
            required: ["pr", "summary"],
        },
        handler: async (args) => {
            const repo = await resolveRepo(args.repo);
            const summary = String(args.summary || "").replace(/\s+/g, " ").trim();
            if (!summary) throw new Error("summary is empty");
            const clipped = summary.length > 140 ? summary.slice(0, 139).trimEnd() + "…" : summary;
            const nextSteps = (Array.isArray(args.nextSteps) ? args.nextSteps : []).map((s) => String(s).trim().slice(0, 160)).filter(Boolean).slice(0, 3);
            updatePr(repo, args.pr, (s) => {
                s.summary = { text: clipped, nextSteps, risk: args.risk || null, at: nowIso() };
                s.summarizing = null;
                addHistory(s, "Summary updated");
            });
            board(repo).broadcast();
            return { ok: true, repo, pr: args.pr, summary: clipped, trimmed: clipped !== summary };
        },
    },
    {
        name: "pr_board_set_next_step",
        description: "Say whose move it is on a PR or issue, and what the move is. The board shows it as the row's state: owner 'you' puts it in the user's 'Your move' box (with choices as buttons, which come back to you as a prompt); 'agent' shows a spinner while the linked session is busy (otherwise it waits on the agent), so set a new step when you finish; author/reviewer/reporter/ci show who it's waiting on. Call it whenever your reply or work leaves the next step with someone, especially the user. It replaces the previous next step; clear: true removes it so the board derives the state from GitHub again.",
        parameters: {
            type: "object",
            properties: {
                repo: repoProp,
                pr: prProp,
                issue: { type: "number", description: "Issue number. Use instead of pr." },
                owner: { type: "string", enum: OWNERS, description: "Who has the ball." },
                action: { type: "string", description: "One plain line: the move, e.g. 'Pick A or B for the memory fix' or 'Approve the dependabot config PR'." },
                choices: { type: "array", items: { type: "string" }, description: "Optional buttons for the user (owner 'you'), e.g. ['A', 'B'] or ['Go', 'Not now']." },
                blocked: { type: "boolean", description: "true = it's blocked (CI red, conflicts, an error) and someone has to fix it." },
                optional: { type: "array", items: { type: "string" }, description: "Optional asks for the user that don't block anything, one plain line each, e.g. ['Judge whether the empty-list edge case matters']. Shown under \"Nothing needed from you\" when the owner isn't you." },
                clear: { type: "boolean", description: "true = remove the explicit next step." },
            },
        },
        handler: async (args) => {
            const repo = await resolveRepo(args.repo);
            const [kind, n] = target(args);
            if (args.clear) {
                updateItem(repo, kind, n, (s) => { s.next = null; });
            } else {
                if (!OWNERS.includes(args.owner)) throw new Error(`owner must be one of: ${OWNERS.join(", ")}`);
                const action = String(args.action || "").replace(/\s+/g, " ").trim().slice(0, 240);
                if (!action) throw new Error("action is empty");
                const choices = (Array.isArray(args.choices) ? args.choices : []).map((x) => String(x).trim().slice(0, 60)).filter(Boolean).slice(0, 4);
                updateItem(repo, kind, n, (s) => {
                    const optional = (Array.isArray(args.optional) ? args.optional : []).map((x) => String(x).replace(/\s+/g, " ").trim().slice(0, 200)).filter(Boolean).slice(0, 3);
                    s.next = { owner: args.owner, action, choices, optional, blocked: !!args.blocked, at: nowIso() };
                    s.ballDone = null;
                    if (args.owner !== "you") s.snoozeUntil = null;
                    if (args.owner !== "agent") s.pending = null;
                    addHistory(s, `Next: ${args.owner} · ${action}`);
                });
            }
            board(repo).broadcast();
            return { ok: true, repo, [kind]: n };
        },
    },
    {
        name: "pr_board_set_explainer",
        description: "Set the plain-language explainer for a PR or issue on the PR board. eli5 = 'Explain like I'm 5': the problem or change with background and a concrete example, why it matters, and where it stands on GitHub. progress = 'Where we are': what we've done in our sessions, the current state, decisions made (with dates), and the next step with who takes it. Write it for a PM or a junior developer. Call it whenever your understanding or a decision changes.",
        parameters: {
            type: "object",
            properties: {
                repo: repoProp,
                pr: prProp,
                issue: { type: "number", description: "Issue number. Use instead of pr." },
                eli5: { type: "string", description: "Markdown, about 120-250 words." },
                progress: { type: "string", description: "Markdown, about 60-150 words. Dates for decisions; end with the next step and who takes it." },
            },
        },
        handler: async (args) => {
            const repo = await resolveRepo(args.repo);
            const [kind, n] = target(args);
            const eli5 = String(args.eli5 || "").trim(), progress = String(args.progress || "").trim();
            if (!eli5 && !progress) throw new Error("Pass eli5, progress, or both.");
            const b = board(repo);
            const item = b.item(kind, n);
            updateItem(repo, kind, n, (s) => {
                s.explainer = {
                    eli5: eli5 ? eli5.slice(0, 6000) : s.explainer?.eli5 || "",
                    progress: progress ? progress.slice(0, 4000) : s.explainer?.progress || "",
                    updatedAt: nowIso(),
                    basis: { headSha: item?.headSha || null, ghUpdatedAt: item?.updatedAt || null },
                };
                s.explainerPending = null;
            });
            b.broadcast();
            return { ok: true, repo, [kind]: n };
        },
    },
    {
        name: "pr_board_reply",
        description: "Post a reply in a PR's thread on the PR board. Use it to answer every \"[PR board] Message about ...\" request; the user reads replies only in the board, not in chat. Markdown: bold, italics, inline code, code blocks, lists and links. To point at something on the board, write an anchor: [[finding:f1]] (a pr-review finding id), [[file:src/x.cs#L12-L20]] (lines in the changes), [[node:d-flow/n-rpc]] (diagramId/nodeId in an architecture diagram), [[gate:ci]] (a readiness gate: copilot, review, discussion, ci, uptodate) or [[thread:r4622965814]] (a GitHub review thread). Each becomes a chip that scrolls the board there and highlights it.",
        parameters: {
            type: "object",
            properties: {
                repo: repoProp,
                pr: prProp,
                issue: { type: "number", description: "Issue number, for an issue with no PR yet. Use instead of pr." },
                text: { type: "string", description: "The reply, in Markdown. Short and self-contained." },
                from: { type: "string", description: "Who answered, e.g. \"Coordinator\" or the linked session's name." },
                focus: { type: "string", description: "Optional anchor (same forms as in text, without brackets, e.g. \"finding:f1\") to scroll to when the reply arrives while the item is open." },
            },
            required: ["text"],
        },
        handler: async (args) => {
            const repo = await resolveRepo(args.repo);
            if (!String(args.text || "").trim()) throw new Error("text is empty");
            const [kind, n] = target(args);
            let msg;
            updateItem(repo, kind, n, (s) => {
                msg = addMessage(s, "agent", String(args.text).trim(), args.from || null);
                if (/^(finding|file|node|gate|thread):\S{1,300}$/.test(String(args.focus || ""))) msg.focus = String(args.focus);
                s.pending = null;
            });
            board(repo).broadcast();
            return { ok: true, repo, [kind]: n, id: msg.id };
        },
    },
    {
        name: "pr_board_set_what_changed",
        description: "Write the \"What changed since you last looked\" summary for a PR (pr) or issue (issue) on the PR board: 2-4 plain sentences (Markdown) on who did what, which files changed and how, and which of our earlier asks are addressed. The board shows it on the row and at the top of the item's panel. Use it when an Auto prompt asks for it.",
        parameters: {
            type: "object",
            properties: {
                repo: repoProp,
                pr: prProp,
                issue: { type: "number", description: "Issue number. Use instead of pr." },
                text: { type: "string", description: "The summary, Markdown, at most about 600 characters." },
            },
            required: ["text"],
        },
        handler: async (args) => {
            const repo = await resolveRepo(args.repo);
            const [kind, n] = target(args);
            const text = String(args.text || "").trim().slice(0, 2000);
            if (!text) throw new Error("Pass text.");
            const b = board(repo);
            const item = b.data ? b.item(kind, n) : null;
            const upTo = (item?.activity || []).map((e) => e.at).filter(Boolean).sort().at(-1) || nowIso();
            updateItem(repo, kind, n, (s) => { s.whatChanged = { text, at: nowIso(), upTo, head: item?.headSha || null }; });
            b.broadcast();
            return { ok: true, repo, [kind]: n };
        },
    },
    {
        name: "pr_board_mailbox_reply",
        description: "Answer a PR board mailbox message: posts your reply as a comment in the item's private tracking issue (never in the public repo) and shows it in the board's thread. Use the commentId from the mailbox prompt. Keep it short and plain; don't include secrets or tokens.",
        parameters: {
            type: "object",
            properties: {
                repo: repoProp, pr: prProp, issue: { type: "number", description: "Issue number. Use instead of pr." },
                commentId: { type: "number", description: "The mailbox comment you're answering (from the prompt)." },
                text: { type: "string", description: "The reply, Markdown." },
                from: { type: "string", description: "Who answers, e.g. the session's name." },
            },
            required: ["commentId", "text"],
        },
        handler: async (args) => {
            const repo = await resolveRepo(args.repo);
            const [kind, n] = target(args);
            const priv = reg.registryFor(repo);
            if (!priv) throw new Error(`${repo} has no private registry, so there's no mailbox.`);
            const text = String(args.text || "").trim();
            if (!text) throw new Error("text is empty");
            const issue = readState(repo).meta.registry?.tracking?.[n] || (await reg.findTrackingIssue(repo, n))?.number;
            if (!issue) throw new Error(`No tracking issue for #${n} in ${priv}.`);
            const { comments } = await reg.issueComments(priv, issue);
            const orig = comments.find((c) => c.id === Number(args.commentId));
            if (!orig) throw new Error(`Comment ${args.commentId} isn't in ${priv}#${issue}.`);
            const local = readState(repo)[kind === "issue" ? "issues" : "prs"][String(n)] || {};
            const from = String(args.from || local.session?.name || "the session").slice(0, 80);
            const r = await reg.postComment(priv, issue, reg.replyBody({ commentId: orig.id, from, session: local.session?.id, machine: reg.machineName(), text, to: orig.user }));
            updateItem(repo, kind, n, (s) => { addMessage(s, "agent", text, `${from} → @${orig.user} via ${shortRepo(priv)}#${issue}`); if (String(s.pending?.id || "").startsWith("mail-")) s.pending = null; });
            board(repo).broadcast();
            return { ok: true, url: r.url };
        },
    },
    {
        name: "pr_board_tick",
        description: "Run the PR board's proactive scheduler once: re-read GitHub, work out which auto runs are due (notice and summarize, re-review after a push, first review, issue follow-through), and start the ones that fit the user's limits. Returns each started run with its prompt: do what each prompt says (they never post to GitHub). Call it on a schedule (for example every 30 minutes) so work starts while the board is closed. dryRun: plan only, start nothing.",
        parameters: { type: "object", properties: { repo: repoProp, dryRun: { type: "boolean", description: "Only show what would start." } } },
        handler: async (args) => {
            // Without repo, tick every repo an open board shows (or the default one).
            const repos = args.repo ? [await resolveRepo(args.repo)] : hostedRepos().length ? hostedRepos() : [await resolveRepo()];
            const results = [];
            for (const repo of repos) {
                const b = board(repo);
                // A tick must see GitHub as it is now; forced reads are spaced 5 s apart, so wait out the gap.
                const gap = MIN_FORCED_GAP_MS - (Date.now() - b.fetchedAt);
                if (b.data && gap > 0) await new Promise((r) => setTimeout(r, gap + 50));
                b.noAuto = true;
                try { await b.refresh({ force: true }); } finally { b.noAuto = false; }
                if (b.error && !(b.error.stale && Date.now() - b.dataAt < STALE_TICK_MS)) { results.push({ repo, error: `Couldn't read GitHub: ${b.error.message}` }); continue; }
                const warning = b.error ? b.error.message : undefined;
                const { started, plan: p } = await b.autoTick({ how: args.dryRun ? "none" : "return" });
                results.push({ repo, warning, paused: !!p?.settings.paused, started, wouldStart: args.dryRun ? (p?.start || []).map(({ events, reply, ...j }) => j) : undefined, queue: p?.queue || [], running: p?.running || [], capacity: p?.capacity || null });
            }
            if (results.length === 1) { if (results[0].error) throw new Error(results[0].error); return results[0]; }
            return { repos: results };
        },
    },
    {
        name: "pr_board_get_queue",
        description: "Read the PR board's proactive queue without starting anything: settings (layers, limits, paused), capacity, what's up next and why it's waiting, what's running, and today's auto runs.",
        parameters: { type: "object", properties: { repo: repoProp } },
        handler: async (args) => {
            const repo = await resolveRepo(args.repo);
            const b = board(repo);
            if (!b.data) { b.noAuto = true; try { await b.refresh(); } finally { b.noAuto = false; } }
            const a = b.snapshot().auto || null;
            return { repo, ...(a ? { settings: a.settings, capacity: a.capacity, queue: a.queue, running: a.running, log: a.log } : { error: b.error?.message || "No GitHub data yet" }) };
        },
    },
    {
        name: "pr_board_link_session",
        description: "Link a Copilot session to a pull request (pr) or an issue (issue) on the PR board, so the board shows it and 'Open chat' can open it. Call right after creating or reusing a session from a PR board request.",
        parameters: {
            type: "object",
            properties: {
                repo: repoProp,
                pr: prProp,
                issue: { type: "number", description: "Issue number, for an issue with no PR yet. Use instead of pr." },
                sessionId: { type: "string", description: "The session's id (the id navigate_to / send_session_message accept)." },
                sessionName: { type: "string", description: "Short display name of the session." },
                branch: { type: "string", description: "For an issue: the session's git branch, so the board can find the issue's PR." },
            },
            required: ["sessionId"],
        },
        handler: async (args) => {
            const repo = await resolveRepo(args.repo);
            const name = args.sessionName ? String(args.sessionName).slice(0, 120) : null;
            const [kind, n] = target(args);
            const pr = updateItem(repo, kind, n, (s) => {
                if (kind === "issue") { s.tracked = true; s.pending = null; if (args.branch) s.branch = String(args.branch).slice(0, 200); }
                s.session = { id: String(args.sessionId), name, linkedAt: nowIso() };
                if (s.agent?.status === "running") s.agent.outcome = `Session started: ${name || args.sessionId}`;
                addHistory(s, `Linked session ${name || args.sessionId}`);
            });
            board(repo).broadcast();
            if (kind === "issue") refreshIfNewIssues(repo, [`issue #${n}`]);
            return { ok: true, repo, [kind]: n, session: pr.session };
        },
    },
    {
        name: "pr_board_set_status",
        description: "Set the agent status line on a PR board card. running = agent working; waiting = the session needs the user's input; waiting_on_others = blocked on someone other than the user, e.g. another approver or the author (put who and what in outcome, e.g. 'needs a second approval from a maintainer'); posted = the draft review was posted to GitHub; done = finished (e.g. queued for merge); failed = gave up (reason in outcome); clear = remove the status.",
        parameters: {
            type: "object",
            properties: {
                repo: repoProp,
                pr: prProp,
                status: { type: "string", enum: ["running", "waiting", "waiting_on_others", "posted", "done", "failed", "clear"] },
                outcome: { type: "string", description: "One short plain-words line shown on the card, e.g. 'Queued for merge' or 'Blocked: build failing'." },
            },
            required: ["pr", "status"],
        },
        handler: async (args) => {
            const repo = await resolveRepo(args.repo);
            const outcome = args.outcome ? String(args.outcome).slice(0, 200) : null;
            const head = board(repo).card(args.pr)?.headSha || null;
            const pr = updatePr(repo, args.pr, (s) => {
                if (args.status === "clear") {
                    s.agent = null;
                    note(s, "Agent status cleared");
                    return;
                }
                if (args.status === "posted") {
                    if (s.draft) s.draft.postedAt = nowIso();
                    s.prReview = { ...(s.prReview || {}), result: "posted", at: nowIso(), postedAt: nowIso(), event: s.postEvent || s.prReview?.event || null, headSha: head || s.prReview?.headSha || null };
                    s.agent = { status: "done", kind: "post", outcome: outcome || "Review posted", updatedAt: nowIso() };
                    userActed(s);
                } else {
                    s.agent = { status: args.status, kind: s.agent?.kind || null, outcome: outcome || s.agent?.outcome || null, updatedAt: nowIso() };
                }
                note(s, `${STATUS_WORDS[args.status]}${outcome ? `: ${outcome}` : ""}`);
            });
            board(repo).broadcast();
            // A posted review changes who's next on GitHub, so don't wait for the next poll.
            if (args.status === "posted") { const b = board(repo); b.fetchedAt = 0; b.refresh(); }
            return { ok: true, repo, pr: args.pr, agent: pr.agent };
        },
    },
    {
        name: "pr_board_attach_draft",
        description: "Attach a draft review file to a PR board card. Moves the card to 'Draft ready' and enables its Post review button. The file must contain exactly the review body to post.",
        parameters: {
            type: "object",
            properties: {
                repo: repoProp,
                pr: prProp,
                path: { type: "string", description: "Absolute path of the draft review Markdown file." },
                recommendation: { type: "string", enum: ["approve", "request_changes", "comment"] },
                summary: { type: "string", description: "One-line summary, e.g. 'Recommends merge; 1 optional nit'." },
            },
            required: ["pr", "path", "recommendation"],
        },
        handler: async (args) => {
            const repo = await resolveRepo(args.repo);
            if (!isAbsolute(args.path) || !existsSync(args.path)) throw new Error(`Draft file not found: ${args.path}. Pass an absolute path to an existing file.`);
            const words = { approve: "recommends approve", request_changes: "recommends request changes", comment: "recommends comment" }[args.recommendation];
            const summary = args.summary ? String(args.summary).slice(0, 200) : null;
            const head = board(repo).card(args.pr)?.headSha || null;
            updatePr(repo, args.pr, (s) => {
                s.draft = { path: args.path, recommendation: args.recommendation, summary, attachedAt: nowIso(), postedAt: null };
                s.prReview = { result: "drafted", at: nowIso(), draftedAt: nowIso(), headSha: head, recommendation: args.recommendation };
                s.agent = { status: "draft_ready", kind: "review", outcome: `Draft ready: ${summary || words}`, updatedAt: nowIso() };
                note(s, `Draft review attached (${words})${summary ? `: ${summary}` : ""}`);
            });
            board(repo).broadcast();
            return { ok: true, repo, pr: args.pr, lane: "draft-ready" };
        },
    },
    {
        name: "pr_board_get_state",
        description: "Read the PR board: each PR's lane, who it's waiting on, linked session, agent status and draft. Pass pr for a single card.",
        parameters: { type: "object", properties: { repo: repoProp, pr: prProp } },
        handler: async (args) => {
            const repo = await resolveRepo(args.repo);
            const b = board(repo);
            await b.refresh();
            const cards = b.snapshot().cards.map(summarizeCard);
            if (args.pr) return cards.find((c) => c.pr === args.pr) || { pr: args.pr, local: readState(repo).prs[String(args.pr)] || null, note: "Not open or recently merged" };
            return { repo, error: b.error, cards };
        },
    },
];

// ---- Canvas ------------------------------------------------------------------

function instanceRepos(ctx) {
    const repos = instances.get(ctx.instanceId);
    if (!repos?.length) throw new CanvasError("not_open", "This canvas instance isn't open.");
    return repos;
}

// An auto run is finished when the agent reports on that item. A next step for the agent, or a "running"
// status, is progress, not the end. A "What changed" summary only finishes a summary run.
async function finishAuto(name, args) {
    if (!["pr_board_reply", "pr_board_set_review", "pr_board_set_next_step", "pr_board_set_what_changed", "pr_board_set_status"].includes(name)) return;
    if (name === "pr_board_set_next_step" && (args.owner === "agent" || args.clear)) return;
    if (name === "pr_board_set_status" && ["running", "clear"].includes(args.status)) return;
    let repo, kind, n;
    try { repo = await resolveRepo(args.repo); [kind, n] = target(args); } catch { return; }
    const run = (readState(repo)[kind === "issue" ? "issues" : "prs"][String(n)] || {}).auto?.running;
    if (!run || (name === "pr_board_set_what_changed" && run.layer !== "notice")) return;
    updateItem(repo, kind, n, (s) => { addHistory(s, `Auto · done: ${run.reason}`); s.auto.running = null; });
    board(repo).broadcast();
}

// The SDK reports a thrown error only as "Tool execution failed", so return the real message instead.
const readableTools = tools.map((tool) => ({
    ...tool,
    handler: async (...a) => {
        try {
            const out = await tool.handler(...a);
            await finishAuto(tool.name, a[0] || {}).catch(() => {});
            return out;
        } catch (e) {
            const message = e?.message || String(e);
            return { textResultForLlm: `Error: ${message}`, resultType: "failure", error: message };
        }
    },
}));

session = await joinSession({
    tools: readableTools,
    canvases: [
        createCanvas({
            id: "pr-board",
            displayName: "PR board",
            description: "Inbox of a GitHub repo's pull requests (or several repos' in one list) grouped by who they wait on, with a per-PR workspace: status, timeline, draft review, review/post/merge buttons and an inline thread with the agent.",
            inputSchema: {
                type: "object",
                additionalProperties: false,
                properties: {
                    repo: { type: "string", pattern: "^[\\w.-]+/[\\w.-]+$", description: "owner/name; defaults to the current repo" },
                    repos: { type: "array", minItems: 1, maxItems: 6, items: { type: "string", pattern: "^[\\w.-]+/[\\w.-]+$" }, description: "Several repos in one board, e.g. [\"microsoft/winappCli\", \"microsoft/win-dev-skills\"]. Rows get a repo tag and a filter." },
                },
            },
            actions: [
                {
                    name: "refresh",
                    description: "Re-read pull request data from GitHub now.",
                    inputSchema: { type: "object", additionalProperties: false, properties: {} },
                    handler: async (ctx) => {
                        const out = [];
                        for (const repo of instanceRepos(ctx)) {
                            const b = board(repo);
                            await b.refresh({ force: true });
                            const snap = b.snapshot();
                            out.push({ repo, ok: !snap.error, error: snap.error, cards: snap.cards.length, fetchedAt: snap.fetchedAt });
                        }
                        return out.length === 1 ? out[0] : { ok: out.every((r) => r.ok), repos: out };
                    },
                },
                {
                    name: "get_board",
                    description: "Return the PRs: group (who it waits on), next step, linked session, agent status and recent thread messages.",
                    inputSchema: { type: "object", additionalProperties: false, properties: { group: { type: "string", enum: GROUPS.map((g) => g.id) } } },
                    handler: async (ctx) => {
                        const out = [];
                        for (const repo of instanceRepos(ctx)) {
                            const b = board(repo);
                            await b.refresh();
                            const all = b.snapshot().cards;
                            out.push({
                                repo,
                                error: b.error,
                                counts: Object.fromEntries(GROUPS.map((g) => [g.id, all.filter((c) => c.group === g.id).length])),
                                cards: all.filter((c) => !ctx.input?.group || c.group === ctx.input.group).map(summarizeCard),
                            });
                        }
                        return out.length === 1 ? out[0] : { repos: out };
                    },
                },
            ],
            open: async (ctx) => {
                let repos;
                try {
                    const asked = ctx.input?.repos?.length ? ctx.input.repos : [ctx.input?.repo];
                    repos = [...new Set(await Promise.all(asked.map((r) => resolveRepo(r))))];
                } catch (e) {
                    throw new CanvasError("repo_unknown", e.message);
                }
                const { port } = await ensureServer();
                instances.set(ctx.instanceId, repos);
                writeEndpoint();
                for (const r of repos) board(r).refresh();
                const qs = new URLSearchParams({ repo: repos[0], t: TOKEN });
                if (repos.length > 1) qs.set("repos", repos.join(","));
                return { title: `PR board · ${repos.map((r) => r.split("/")[1]).join(" + ")}`, status: "Pull requests", url: `http://127.0.0.1:${port}/?${qs}` };
            },
            onClose: async (ctx) => {
                instances.delete(ctx.instanceId);
                if (!instances.size && serverEntry) {
                    removeEndpoint();
                    const { server } = serverEntry;
                    serverEntry = null;
                    server.closeAllConnections?.();
                    await new Promise((r) => server.close(() => r()));
                }
            },
        }),
    ],
});

// Mirror the agent's work on a board request into the thread's "replying" bubble (see stream.mjs).
session.on((event) => {
    try {
        streamer.handle(event);
    } catch {}
});
