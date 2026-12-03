// GitHub's own fields for an agent review, kept in sync by the board so anyone sees the state without the extension:
// - the assignee: whoever claimed the review;
// - one state label (agent-reviewing, ready-for-review, needs-author-response, agent-preparing, agent-blocked);
// - an `agent-review` commit status on the PR head: "login · machine · doing", pending while working, success when done.
// Writes go only to repos on the allowlist (a sandbox until the team approves a repo), and only when something changed.
import { execFile } from "node:child_process";

export const STATE_LABELS = {
    "agent-reviewing": ["1D76DB", "A reviewer agent is reviewing this PR now (see the agent-review check)"],
    "ready-for-review": ["0E8A16", "Agent work and technical checks complete; awaiting review or re-review"],
    "needs-author-response": ["F47E22", "Waiting on the author"],
    "agent-preparing": ["6E4A33", "Agent is addressing feedback or completing required validation and CI"],
    "agent-blocked": ["D93F0B", "Agent cannot address feedback or fix CI without help, or needs author input"],
};
export const STATUS_CONTEXT = "agent-review";

// Off by default: a repo is turned on in the board's config.json ("fieldsRepos"). The public winappCli repo stays
// off in this preview, whatever the config says, until the team agrees to it.
const NEVER = new Set(["microsoft/winappcli"]);
let writable = new Set();
export function configureFields(repos = []) { writable = new Set((repos || []).map((r) => String(r).trim().toLowerCase()).filter((r) => r && !NEVER.has(r))); }
export const canWriteFields = (repo) => writable.has(String(repo || "").toLowerCase());

function ghApi(args) {
    return new Promise((resolve, reject) => {
        execFile("gh", ["api", ...args], { timeout: 30000, maxBuffer: 8 * 1024 * 1024, windowsHide: true }, (err, stdout, stderr) => {
            if (err) return reject(new Error(String(stderr || err.message).trim().split(/\r?\n/).slice(-2).join(" ") || "gh failed"));
            try { resolve(stdout ? JSON.parse(stdout) : null); } catch { resolve(null); }
        });
    });
}

const ensured = new Set();
async function ensureLabel(repo, name) {
    if (ensured.has(`${repo}#${name}`)) return;
    const [color, description] = STATE_LABELS[name] || ["EDEDED", ""];
    await ghApi(["-X", "POST", `repos/${repo}/labels`, "-f", `name=${name}`, "-f", `color=${color}`, "-f", `description=${description}`]).catch((e) => { if (!/already_exists|422/i.test(e.message)) throw e; });
    ensured.add(`${repo}#${name}`);
}

/**
 * Make the PR's fields match `want`, writing only what differs from what's there.
 * want: { assignee: login|null, label: state label|null, status: { sha, state, description, url } | null }
 * pr:   { number, assignees: [login], labels: [name], headSha }
 * last: what the board wrote last time ({ assignee, label, status }), so it only removes what it added.
 * Returns the new `last`, and the writes it made (for the log and tests).
 */
export async function applyFields(repo, pr, want, last = {}) {
    if (!canWriteFields(repo)) throw new Error(`The board doesn't write GitHub fields on ${repo} (not on its allowlist).`);
    const writes = [];
    const n = pr.number;
    // The board's snapshot can be a couple of minutes old, so trust what the board wrote last over it.
    const assignees = new Set((pr.assignees || []).map((a) => a.toLowerCase()));
    if (want.assignee && (!assignees.has(want.assignee.toLowerCase()) || last.assignee !== want.assignee)) {
        await ghApi(["-X", "POST", `repos/${repo}/issues/${n}/assignees`, "-f", `assignees[]=${want.assignee}`]);
        writes.push(`assign @${want.assignee}`);
    }
    if (!want.assignee && last.assignee) {
        await ghApi(["-X", "DELETE", `repos/${repo}/issues/${n}/assignees`, "-f", `assignees[]=${last.assignee}`]);
        writes.push(`unassign @${last.assignee}`);
    }
    // One state label at a time: drop the other state labels, then add the wanted one. A label someone already
    // removed answers 404, which is fine.
    const labels = new Set(pr.labels || []);
    if (want.label) {
        for (const l of Object.keys(STATE_LABELS)) {
            if (l !== want.label && (labels.has(l) || l === last.label)) {
                await ghApi(["-X", "DELETE", `repos/${repo}/issues/${n}/labels/${encodeURIComponent(l)}`]).catch((e) => { if (!/404|Not Found/i.test(e.message)) throw e; });
                writes.push(`-${l}`);
            }
        }
        if (!labels.has(want.label) || last.label !== want.label) {
            await ensureLabel(repo, want.label);
            await ghApi(["-X", "POST", `repos/${repo}/issues/${n}/labels`, "-f", `labels[]=${want.label}`]);
            writes.push(`+${want.label}`);
        }
    }
    const s = want.status, ls = last.status;
    if (s && s.sha && !(ls && ls.sha === s.sha && ls.state === s.state && ls.description === s.description)) {
        await ghApi(["-X", "POST", `repos/${repo}/statuses/${s.sha}`, "-f", `state=${s.state}`, "-f", `context=${STATUS_CONTEXT}`, "-f", `description=${String(s.description).slice(0, 140)}`, ...(s.url ? ["-f", `target_url=${s.url}`] : [])]);
        writes.push(`status ${s.state}: ${s.description}`);
    }
    return { last: { assignee: want.assignee || null, label: want.label || null, status: s ? { sha: s.sha, state: s.state, description: s.description } : ls || null }, writes };
}
