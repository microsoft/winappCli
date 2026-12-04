// GitHub as the board's shared memory, in a PRIVATE repo only (never the public one):
// - a tracking issue per public PR or issue, titled "<repo name>#<n> · <title>", labeled board:tracking;
// - one comment per session, edited only by the board that owns it (who, machine, role, state, next step);
// - a mailbox: comments that start with <!-- board:mailbox to=... --> are delivered into the addressed session,
//   and the session's answer comes back as a <!-- board:mailbox-reply ... --> comment.
import { execFile } from "node:child_process";
import { hostname } from "node:os";

const DEFAULT_MAP = { "microsoft/winappcli": "microsoft/winappcli-private" };
let map = process.env.PR_BOARD_REGISTRY === "off" ? {} : { ...DEFAULT_MAP }; // "off": no shared memory (the live smoke test)
// Tests (and other teams) point a public repo at its private registry: { "owner/public": "owner/private" }.
export function configureRegistry(m = null) {
    map = Object.fromEntries(Object.entries(m || DEFAULT_MAP).map(([k, v]) => [k.toLowerCase(), v]));
    etags.clear(); perms.clear(); listCache.clear(); indexIssues.clear();
}
export const DEFAULT_REGISTRY = DEFAULT_MAP;
export const registryFor = (repo) => map[String(repo || "").toLowerCase()] || null;
export const machineName = () => hostname();
export const LABEL = "board:tracking";

// Every write goes through here: only to a configured private registry, never to the public repo itself.
function assertRegistry(priv) {
    // A repo can be its own registry (a private repo tracks its own PRs); a public repo with a separate registry never is.
    const own = map[String(priv || "").toLowerCase()];
    if (!priv || !Object.values(map).includes(priv) || (own && own.toLowerCase() !== priv.toLowerCase())) throw new Error(`Refusing to write outside the private registry (${priv})`);
}

// `gh api -i`: status, headers and JSON body. A 304 makes gh exit 1, but it's an answer, not an error.
function ghRaw(args, { timeoutMs = 30000 } = {}) {
    return new Promise((resolve, reject) => {
        execFile("gh", ["api", "-i", ...args], { timeout: timeoutMs, maxBuffer: 16 * 1024 * 1024, windowsHide: true }, (err, stdout, stderr) => {
            const out = String(stdout || "");
            const m = out.match(/^HTTP\/[\d.]+ (\d{3})/);
            if (m) {
                const status = Number(m[1]);
                const cut = out.search(/\r?\n\r?\n/);
                const head = cut < 0 ? out : out.slice(0, cut);
                const rest = cut < 0 ? "" : out.slice(cut).trim();
                const headers = {};
                for (const line of head.split(/\r?\n/).slice(1)) { const i = line.indexOf(":"); if (i > 0) headers[line.slice(0, i).trim().toLowerCase()] = line.slice(i + 1).trim(); }
                let body = null;
                try { body = rest ? JSON.parse(rest) : null; } catch { body = null; }
                if (status < 400) return resolve({ status, headers, body });
                return reject(new Error(`HTTP ${status}: ${body?.message || "GitHub refused the request"}`));
            }
            const t = String(stderr || err?.message || "");
            if (/\b304\b|Not Modified/i.test(t)) return resolve({ status: 304, headers: {}, body: null });
            if (err) return reject(new Error(t.trim().split(/\r?\n/).slice(-2).join(" ") || "gh failed"));
            resolve({ status: 200, headers: {}, body: null });
        });
    });
}

// ---- Tracking issues ---------------------------------------------------------------------------------

const listCache = new Map(); // priv -> { at, issues }
// "winappCli#12" for the registry owner's own repos; a fork or another owner's repo keeps its owner: "nmetulev/winappCli#12".
const itemRef = (repo, n) => { const priv = registryFor(repo); return `${priv && priv.split("/")[0].toLowerCase() === repo.split("/")[0].toLowerCase() ? repo.split("/")[1] : repo}#${n}`; };
export const trackingTitle = (repo, n, title) => `${itemRef(repo, n)} · ${String(title || "").slice(0, 200)}`;
const titlePrefix = (repo, n) => `${itemRef(repo, n)} ·`;

async function trackingIssues(priv, { fresh = false } = {}) {
    const hit = listCache.get(priv);
    if (hit && !fresh && Date.now() - hit.at < 60_000) return hit.issues;
    const issues = [];
    for (let page = 1; page <= 5; page++) {
        const r = await ghRaw([`repos/${priv}/issues?labels=${encodeURIComponent(LABEL)}&state=all&per_page=100&page=${page}`]);
        const batch = (r.body || []).filter((i) => !i.pull_request).map((i) => ({ number: i.number, title: i.title, url: i.html_url }));
        issues.push(...batch);
        if (batch.length < 100) break;
    }
    listCache.set(priv, { at: Date.now(), issues });
    return issues;
}

// The tracking issue for a public item, or null. With create, make it (and the label) on first use.
export async function findTrackingIssue(repo, n, { create = false, title = "", url = "" } = {}) {
    const priv = registryFor(repo);
    if (!priv) return null;
    const pre = titlePrefix(repo, n);
    let found = (await trackingIssues(priv)).find((i) => i.title.startsWith(pre));
    if (!found && create) found = (await trackingIssues(priv, { fresh: true })).find((i) => i.title.startsWith(pre));
    if (found || !create) return found ? { ...found, repo: priv } : null;
    assertRegistry(priv);
    await ghRaw(["-X", "POST", `repos/${priv}/labels`, "-f", `name=${LABEL}`, "-f", "color=8250df", "-f", "description=PR board: one issue per public PR or issue"]).catch(() => {}); // 422 when it exists
    // The public link is in a code span, so GitHub doesn't add a cross-reference to the public PR.
    const body = [
        `Tracking issue for \`${url || `https://github.com/${repo}/pull/${n}`}\`, kept by the PR board.`,
        "",
        "- Each **session comment** below is edited by the board that runs that session: who, which machine, role, state and next step.",
        "- To message a session, use **Message** in the board's \"Work on this PR\" strip, or start a comment with `<!-- board:mailbox to=session:<id> -->` (or `to=user:<login>` / `to=role:author`). Only people with write access to this repo are delivered.",
    ].join("\n");
    const r = await ghRaw(["-X", "POST", `repos/${priv}/issues`, "-f", `title=${trackingTitle(repo, n, title)}`, "-f", `body=${body}`, "-f", `labels[]=${LABEL}`]);
    const made = { number: r.body.number, title: r.body.title, url: r.body.html_url, repo: priv };
    listCache.get(priv)?.issues.push(made);
    return made;
}

// ---- Comments ------------------------------------------------------------------------------------------

const etags = new Map(); // priv#issue -> { etag, comments }
// All comments of a tracking issue, using the ETag so an unchanged issue costs a free 304.
export async function issueComments(priv, issue) {
    const key = `${priv}#${issue}`;
    const hit = etags.get(key);
    const r = await ghRaw([`repos/${priv}/issues/${issue}/comments?per_page=100`, ...(hit?.etag ? ["-H", `If-None-Match: ${hit.etag}`] : [])]);
    if (r.status === 304 && hit) return { changed: false, comments: hit.comments };
    const comments = (r.body || []).map((c) => ({ id: c.id, user: c.user?.login, at: c.created_at, updatedAt: c.updated_at, url: c.html_url, body: c.body || "", eyes: c.reactions?.eyes || 0, rocket: c.reactions?.rocket || 0, nodeId: c.node_id || null }));
    etags.set(key, { etag: r.headers.etag || null, comments });
    return { changed: true, comments };
}
export const forgetComments = (priv, issue) => etags.delete(`${priv}#${issue}`);
// Who last edited a comment (GitHub's REST API only says who wrote it). Ticking a task-list box is an edit.
export async function commentEditor(nodeId) {
    if (!nodeId) return null;
    const r = await ghRaw(["graphql", "-f", "query=query($id: ID!) { node(id: $id) { ... on IssueComment { editor { login } lastEditedAt } } }", "-f", `id=${nodeId}`]);
    const n = r.body?.data?.node;
    return n ? { login: n.editor?.login || null, at: n.lastEditedAt || null } : null;
}

export async function postComment(priv, issue, body) {
    assertRegistry(priv);
    const r = await ghRaw(["-X", "POST", `repos/${priv}/issues/${issue}/comments`, "-f", `body=${body}`]);
    forgetComments(priv, issue);
    return { id: r.body.id, url: r.body.html_url };
}
export async function editComment(priv, id, body) {
    assertRegistry(priv);
    await ghRaw(["-X", "PATCH", `repos/${priv}/issues/comments/${id}`, "-f", `body=${body}`]);
}
export async function react(priv, id, content) {
    assertRegistry(priv);
    await ghRaw(["-X", "POST", `repos/${priv}/issues/comments/${id}/reactions`, "-f", `content=${content}`]);
}

// Write access to the private repo, from the collaborator permission API (not author_association), cached.
const perms = new Map(); // priv#login -> { at, ok }
export async function canWrite(priv, login) {
    const key = `${priv}#${String(login).toLowerCase()}`;
    const hit = perms.get(key);
    if (hit && Date.now() - hit.at < 10 * 60_000) return hit.ok;
    let ok = false;
    try { ok = ["admin", "maintain", "write"].includes((await ghRaw([`repos/${priv}/collaborators/${encodeURIComponent(login)}/permission`])).body?.permission); } catch { ok = false; }
    perms.set(key, { at: Date.now(), ok });
    return ok;
}

// ---- Session comments --------------------------------------------------------------------------------

// Safe inside an HTML comment attribute: no whitespace, quotes, ">" or "--" (which would end the comment).
const attr = (s) => String(s ?? "").replace(/\s+/g, "_").replace(/[>"]/g, "").replace(/-{2,}/g, "-").slice(0, 80);
const sessionMarker = (r) => `<!-- board:session id=${attr(r.id)} project=${attr(r.project || "")} machine=${attr(r.machine)} user=${attr(r.user)} -->`;
const b64 = (o) => Buffer.from(JSON.stringify(o), "utf8").toString("base64");
const clock = (iso) => new Date(iso).toISOString().slice(11, 16) + " UTC";

export function sessionCommentBody(r) {
    return [
        sessionMarker(r),
        `**${r.name ? `\`${r.name.replace(/`/g, "'")}\`` : "A session"}** · ${r.role || "working on it"} · on **${r.machine}** by @${r.user}`,
        `- **State:** ${r.state}${r.step ? ` · ${r.step}` : ""}`,
        ...(r.next ? [`- **Next:** ${r.next}`] : []),
        ...(r.branch || r.head ? [`- **${r.branch ? "Branch" : "Head"}:** ${r.branch ? `\`${r.branch}\`` : ""}${r.branch && r.head ? " @ " : ""}${r.head ? `\`${String(r.head).slice(0, 7)}\`` : ""}`] : []),
        `- **Last check-in:** ${clock(r.checkin)} · session \`${r.id}\``,
        "",
        `<!-- board:data ${b64(r)} -->`,
    ].join("\n");
}
export function parseSessionComment(c) {
    const m = c.body.match(/^<!-- board:session id=(\S+) /);
    if (!m) return null;
    const d = c.body.match(/<!-- board:data ([A-Za-z0-9+/=]+) -->/);
    let data = {};
    try { data = d ? JSON.parse(Buffer.from(d[1], "base64").toString("utf8")) : {}; } catch { data = {}; }
    return { ...data, id: data.id || m[1], commentId: c.id, author: c.user, url: c.url, updatedAt: c.updatedAt };
}

// ---- Mailbox -----------------------------------------------------------------------------------------

export function mailboxBody(to, text, { fromName = null } = {}) {
    return `<!-- board:mailbox to=${to} -->\n${fromName ? `**Message for ${fromName}**\n\n` : ""}${String(text).trim()}`;
}
export function parseMailbox(c) {
    const m = c.body.match(/^\s*<!-- board:mailbox to=(session|user|role):([^\s>]+) -->\s*/);
    if (!m) return null;
    const text = c.body.slice(m[0].length).replace(/^\*\*Message for [^*]+\*\*\s*/, "").trim();
    return { commentId: c.id, from: c.user, at: c.at, url: c.url, toKind: m[1], to: m[2], text, eyes: c.eyes, rocket: c.rocket };
}
export function replyBody({ commentId, from, session, machine, text, to }) {
    return [`<!-- board:mailbox-reply to=comment:${commentId} session=${attr(session || "")} machine=${attr(machine)} -->`,
        `**Reply from ${from ? `\`${String(from).replace(/`/g, "'")}\`` : "the session"}**${to ? ` to @${to}` : ""}:`, "", String(text).trim()].join("\n");
}
export function parseReply(c) {
    const m = c.body.match(/^<!-- board:mailbox-reply to=comment:(\d+)/);
    if (!m) return null;
    return { commentId: c.id, inReplyTo: Number(m[1]), at: c.at, url: c.url, author: c.user, text: c.body.replace(/^<!--[^>]*-->\s*/, "").trim() };
}

export async function deleteComment(priv, id) {
    assertRegistry(priv);
    await ghRaw(["-X", "DELETE", `repos/${priv}/issues/comments/${id}`]);
}

// ---- Index: one issue per registry, one comment per board (user + machine) --------------------------------
// Each board lists the PRs it claimed and where they stand, so any board (and the browser list view) reads the
// whole team's state in one request. Only the board that owns a comment edits it, so writes never conflict.

export const INDEX_LABEL = "board:index";
export const INDEX_TITLE = "PR board index";
const indexIssues = new Map(); // priv -> number
export async function findIndexIssue(priv, { create = false } = {}) {
    if (indexIssues.has(priv)) return indexIssues.get(priv);
    const r = await ghRaw([`repos/${priv}/issues?labels=${encodeURIComponent(INDEX_LABEL)}&state=open&per_page=10`]);
    let n = (r.body || []).find((i) => !i.pull_request && i.title === INDEX_TITLE)?.number || null;
    if (!n && create) {
        assertRegistry(priv);
        await ghRaw(["-X", "POST", `repos/${priv}/labels`, "-f", `name=${INDEX_LABEL}`, "-f", "color=8250df", "-f", "description=PR board: who claimed which review"]).catch(() => {});
        const body = "Kept by the PR board. Each comment below belongs to one person's board on one machine and lists the reviews it claimed. Don't edit them by hand.";
        n = (await ghRaw(["-X", "POST", `repos/${priv}/issues`, "-f", `title=${INDEX_TITLE}`, "-f", `body=${body}`, "-f", `labels[]=${INDEX_LABEL}`])).body.number;
    }
    if (n) indexIssues.set(priv, n);
    return n;
}
export function indexCommentBody({ user, machine, at, items }) {
    const rows = items.map((i) => `| ${i.repo.split("/")[1]}#${i.n} | ${i.stateText} | ${String(i.next).replace(/\|/g, "/")} |`);
    return [
        `<!-- board:index user=${attr(user)} machine=${attr(machine)} -->`,
        `**@${user}'s board on ${machine}** · ${items.length ? `${items.length} claimed` : "nothing claimed"} · updated ${clock(at)}`,
        ...(items.length ? ["", "| PR | State | Next |", "|---|---|---|", ...rows] : []),
        "",
        `<!-- board:data ${b64({ v: 1, user, machine, at, items })} -->`,
    ].join("\n");
}
export function parseIndexComment(c) {
    const m = c.body.match(/^<!-- board:index user=(\S+) machine=(\S+) -->/);
    if (!m) return null;
    const d = c.body.match(/<!-- board:data ([A-Za-z0-9+/=]+) -->/);
    let data = {};
    try { data = d ? JSON.parse(Buffer.from(d[1], "base64").toString("utf8")) : {}; } catch { data = {}; }
    return { user: data.user || m[1], machine: data.machine || m[2], at: data.at || c.updatedAt, items: Array.isArray(data.items) ? data.items : [], commentId: c.id, author: c.user };
}
// Every board's entry in the index, trusting only comments whose author is the board's own user.
export async function readIndex(priv) {
    const n = await findIndexIssue(priv);
    if (!n) return { issue: null, boards: [] };
    const { comments } = await issueComments(priv, n);
    return { issue: n, boards: comments.map(parseIndexComment).filter((x) => x && x.author && x.author.toLowerCase() === String(x.user).toLowerCase()) };
}