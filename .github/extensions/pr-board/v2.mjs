// PR board v2: where a claimed review stands, worked out from the board's own state for one PR.
// The same view drives the GitHub fields (assignee, state label, agent-review status), the PR list line,
// the "Agent review" box on the PR page and the private index other boards read.
import { sameCommit } from "./github.mjs";
import { isBlockingFinding } from "./review.mjs";

export const STEPS = ["Claimed", "Reviewing", "Decide findings", "Author fixing", "Re-review", "Ready", "Merged"];
const plural = (n, one, many = `${one}s`) => `${n} ${n === 1 ? one : many}`;
const hhmm = (iso) => new Date(iso || Date.now()).toISOString().slice(11, 16) + " UTC";

// Findings the reviewer still has to decide on: open ones (fixed ones are only kept for the record).
export function openFindings(review) {
    return (review?.findings || []).filter((f) => f.status !== "fixed");
}

/**
 * The review's phase for a PR this board claimed.
 * phase: reviewing | decide | fixing | rereview | ready | merged
 */
export function phaseOf(card, local) {
    const v2 = local.v2 || {};
    if (card.section === "merged" || card.lane === "merged") return { phase: "merged", step: 6 };
    const head = card.headSha;
    const review = local.review || null;
    const reviewHead = local.prReview?.headSha || review?.headSha || null;
    const busy = local.agent?.status === "running" || local.sync?.activity === "busy";
    const findings = openFindings(review);
    const dec = v2.decisions || {};
    const undecided = findings.filter((f) => !dec[f.id]);
    const addressed = findings.filter((f) => dec[f.id]?.d === "address");
    const delta = local.deltaCheck;
    const checkedHere = (reviewHead && sameCommit(reviewHead, head)) || (delta?.headSha && sameCommit(delta.headSha, head));
    const counts = { fixed: (review?.findings || []).filter((f) => f.status === "fixed").length, total: findings.length, undecided: undecided.length, addressed: addressed.length, skipped: findings.filter((f) => dec[f.id]?.d === "skip").length, blocking: undecided.filter(isBlockingFinding).length };
    if (!review) return { phase: "reviewing", step: 1, counts };
    if (undecided.length) return { phase: "decide", step: 2, counts };
    if (addressed.length) {
        if (!v2.decidedHead || sameCommit(v2.decidedHead, head)) return { phase: "fixing", step: 3, counts };
        if (!checkedHere || busy) return { phase: "rereview", step: 4, counts };
        if (delta?.headSha && sameCommit(delta.headSha, head) && delta.blocking > 0) return { phase: "decide", step: 4, counts: { ...counts, blocking: delta.blocking }, deltaBlocking: delta.blocking };
    }
    return { phase: "ready", step: 5, counts };
}

/** Everything the PR page and the list need for one PR, from this board's point of view. */
export function itemView(card, local, { viewer, machine, authorAgent = null, trackingUrl = null, now = Date.now() } = {}) {
    const v2 = local.v2 || {};
    const claim = v2.claim || null;
    const base = { number: card.number, title: card.title, author: card.author, headSha: card.headSha, steps: STEPS, trackingUrl, reviewed: !!local.review };
    if (!claim) {
        const draft = card.isDraft;
        const own = card.author === viewer;
        return { ...base, claimed: false, phase: card.section === "merged" ? "merged" : "unclaimed", step: card.section === "merged" ? 6 : -1, kind: "open",
            stateText: "Not claimed", next: draft ? "Draft: not ready for review yet" : "No one is reviewing this yet",
            canClaim: !draft && card.section !== "merged",
            callout: { tone: "neutral", title: "No one is reviewing this yet", text: draft ? "This is still a draft." : own ? "It's your PR: claim it to have an agent on one of your machines run pr-review before teammates look. The team sees who has it." : "Claim it and an agent on one of your machines runs pr-review. The team sees who has it.", action: draft ? null : "claim" } };
    }
    const p = phaseOf(card, local);
    const author = authorAgent ? `${authorAgent.user}'s agent` : `${card.author}`;
    const authorWhere = authorAgent ? ` on ${authorAgent.machine}` : "";
    const c = p.counts || {};
    const views = {
        reviewing: { kind: "work", stateText: "Reviewer agent working", next: `Started on ${claim.machine} · ${hhmm(claim.at)}`, label: "agent-reviewing", doing: "reviewing", pending: true,
            callout: { tone: "info", title: `pr-review started on ${claim.machine}`, text: "Usually about 40 minutes. The Review and Architecture tabs appear when it's done. Nothing needed from you.", action: "watch" } },
        decide: { kind: "you", stateText: "Your move", next: p.deltaBlocking ? `Decide ${plural(p.deltaBlocking, "new blocking problem")}` : `Decide ${plural(c.undecided, "finding")}`, label: "ready-for-review", doing: `review done · ${plural(c.undecided, "finding")} to decide`,
            callout: { tone: "attention", title: p.deltaBlocking ? `The re-check found ${plural(p.deltaBlocking, "blocking problem")}` : `Decide ${plural(c.undecided, "finding")}`, text: `${c.blocking} blocking, ${c.undecided - c.blocking} minor. Pick what the author's agent should fix and what to skip. Nothing is posted on the PR.`, action: "review" } },
        fixing: { kind: authorAgent ? "work" : "wait", stateText: authorAgent ? "Author agent fixing" : "Waiting on author", next: `${plural(c.addressed, "finding")} sent to ${author}${authorWhere}`,
            label: authorAgent ? "agent-preparing" : "needs-author-response", doing: `waiting on ${plural(c.addressed, "fix", "fixes")} from ${card.author}`,
            callout: { tone: "info", title: `${authorAgent ? "The author's agent is" : `Waiting on ${card.author} to fix`} ${authorAgent ? "fixing " : ""}${plural(c.addressed, "finding")}`, text: `${authorAgent ? `Running${authorWhere}. ` : "Sent privately through the mailbox. "}Your agent re-checks the new commits when they land.`, action: "agent" } },
        rereview: { kind: "work", stateText: "Reviewer agent working", next: "Re-checking the new commits", label: "agent-reviewing", doing: "re-checking new commits", pending: true,
            callout: { tone: "info", title: "Re-checking the new commits", text: "A blocking-only check: did the fixes work, and did anything new break?", action: "watch" } },
        ready: { kind: "you", stateText: "Your move", next: c.fixed ? `Approve: ${plural(c.fixed, "fix", "fixes")} checked` : c.skipped ? `Approve: ${plural(c.skipped, "finding")} skipped` : "Approve: review clean", label: "ready-for-review", doing: "ready to approve",
            callout: { tone: "attention", title: "Ready for your approval", text: c.fixed || c.total ? `${plural(c.fixed, "fix", "fixes")} checked, ${c.skipped} skipped. Approve it on Files changed.` : "The review found nothing to fix.", action: "approve" } },
        merged: { kind: "wait", stateText: "Merged", next: "Done", label: null, doing: "merged",
            callout: { tone: "neutral", title: "Merged", text: "Nothing left to do.", action: null } },
    };
    const v = views[p.phase];
    return {
        ...base, claimed: true, mine: claim.by === viewer, claim, phase: p.phase, step: p.step, counts: c, kind: v.kind, stateText: v.stateText, next: v.next, callout: v.callout,
        fields: v.label ? { assignee: claim.by, label: v.label, status: card.headSha ? { sha: card.headSha, state: v.pending ? "pending" : "success", description: `${claim.by} · ${claim.machine} · ${v.doing} · since ${hhmm(v2.phaseAt?.[p.phase] || claim.at)}`, url: trackingUrl } : null } : null,
    };
}

/** What release writes: nobody assigned, back to ready-for-review, and a status that says the review was released. */
export function releasedFields(card, viewer, trackingUrl = null) {
    return { assignee: null, label: "ready-for-review", status: card.headSha ? { sha: card.headSha, state: "success", description: `no one is reviewing · released by ${viewer}`, url: trackingUrl } : null };
}

/** The list line for a PR someone else's board claimed, from the private index (or GitHub's own fields). */
export function teammateView(card, entry, viewer) {
    if (entry) {
        const theirMove = entry.phase === "decide" || entry.phase === "ready";
        if (entry.phase === "fixing" && card.author === viewer) return { kind: "you", stateText: "Your move", next: `Fix ${entry.next.replace(/ sent to .*/, "")} from ${entry.user}'s review`, claim: { by: entry.user, machine: entry.machine }, step: entry.step, phase: entry.phase };
        return { kind: entry.kind === "work" ? "work" : "wait", stateText: theirMove ? `Waiting on ${entry.user}` : entry.stateText, next: entry.next, claim: { by: entry.user, machine: entry.machine }, step: entry.step, phase: entry.phase };
    }
    const who = (card.assignees || [])[0];
    const label = (card.labels || []).find((l) => ["agent-reviewing", "agent-preparing", "needs-author-response", "agent-blocked"].includes(l));
    if (!who && !label) return null;
    const text = { "agent-reviewing": "Reviewer agent working", "agent-preparing": "Author agent fixing", "needs-author-response": "Waiting on author", "agent-blocked": "Agent blocked" }[label] || `Claimed by ${who}`;
    return { kind: label === "agent-reviewing" || label === "agent-preparing" ? "work" : "wait", stateText: text, next: who ? `Assigned to ${who}` : "", claim: who ? { by: who, machine: null } : null, step: -1, phase: "other" };
}

/** One entry in this board's index comment: what other boards show for a PR it claimed. */
export function indexEntry(repo, view, at) {
    return { repo, n: view.number, user: view.claim.by, machine: view.claim.machine, phase: view.phase, step: view.step, kind: view.kind, stateText: view.stateText, next: view.next, since: view.claim.at, at };
}

/** The private mailbox text that asks the author's agent to address one finding. */
export function addressText(repo, card, f, viewer) {
    const where = (f.files || []).filter((x) => x.path).map((x) => `\`${x.path}${x.line ? `:${x.line}` : ""}\``).join(", ");
    return [
        `@${viewer}'s review of ${repo}#${card.number} asks you to address this finding. It was sent privately and isn't posted on the PR.`,
        "",
        `**${String(f.title || "").trim()}**${f.severity ? ` (${f.severity}${isBlockingFinding(f) ? ", blocking" : ""})` : ""}${where ? ` · ${where}` : ""}`,
        "",
        ...(f.recommendation ? [String(f.recommendation).trim(), ""] : []),
        ...(f.description ? [String(f.description).trim(), ""] : []),
        `Fix it on the PR branch (batch fixes into one push), then reply here with what changed.`,
    ].join("\n");
}

// ---- The review on github.com, with nothing installed -------------------------------------------------------
// One comment on the PR's private tracking issue, kept current by the claimer's board: where it stands, the
// verdict, a plain explanation, a Mermaid diagram and the findings as a task list. Ticking "Address" or "Skip"
// there is the same as the extension's buttons; unticking undoes it.

const VERDICT = { approve: "Approve", "approve-with-comments": "Approve with comments", "needs-discussion": "Needs discussion", "request-changes": "Request changes" };
const mmText = (s) => String(s ?? "").replace(/["<>]/g, "'").replace(/[\r\n]+/g, " ").slice(0, 60);

/** A review diagram (flow or layers) as a Mermaid flowchart, colored like the board: new, changed, outside. */
export function diagramToMermaid(d) {
    if (!d || d.kind === "sequence" || !(d.nodes || []).length) return null;
    const id = (x) => `n_${String(x).replace(/[^\w]/g, "_")}`;
    const cls = (n) => (n.kind === "external" || n.status === "external" ? "ext" : n.status === "added" ? "added" : n.status === "modified" || n.status === "removed" ? "changed" : "same");
    const lines = [`flowchart ${d.direction === "TB" ? "TB" : "LR"}`];
    for (const n of d.nodes) lines.push(`    ${id(n.id)}["${mmText(n.label)}${n.sublabel ? `<br/>${mmText(n.sublabel)}` : ""}"]:::${cls(n)}`);
    for (const e of d.edges || []) lines.push(`    ${id(e.from)} -->${e.label ? `|${mmText(e.label)}|` : ""} ${id(e.to)}`);
    lines.push("    classDef added fill:#dafbe1,stroke:#1a7f37,color:#1f2328", "    classDef changed fill:#fff8c5,stroke:#9a6700,color:#1f2328",
        "    classDef ext fill:#ffffff,stroke:#8c959f,stroke-dasharray:4 3,color:#1f2328", "    classDef same fill:#f6f8fa,stroke:#d0d7de,color:#1f2328");
    return lines.join("\n");
}

const box = (on) => (on ? "[x]" : "[ ]");
const loc = (f) => (f.files || []).filter((x) => x.path).slice(0, 2).map((x) => `\`${x.path}${x.line ? `:${x.line}` : ""}\``).join(", ");
const clock = (iso) => new Date(iso || Date.now()).toISOString().slice(11, 16) + " UTC";

/** The review comment's Markdown. view is itemView(...) (or null after a release). */
export function reviewCommentBody({ repo, card, local, view, viewer, explainer = null, released = null }) {
    const review = local.review || {};
    const dec = local.v2?.decisions || {};
    const n = card.number;
    const out = [`<!-- board:review pr=${n} head=${String(card.headSha || "").slice(0, 12)} -->`];
    const verdict = VERDICT[review.verdict] || "Review";
    out.push(`## 🤖 Agent review of ${repo.split("/")[1]}#${n}: ${verdict}${review.risk ? ` · ${review.risk} risk` : ""}`, "");
    if (view?.claimed) {
        const steps = view.steps.map((s, i) => (i < view.step ? `✅ ${s}` : i === view.step ? `**▶ ${s}**` : s)).join(" → ");
        out.push(`**${view.stateText}:** ${view.next}`, "", steps, "",
            `Reviewer: @${view.claim.by} on \`${view.claim.machine}\`${local.prReview?.headSha || review.headSha ? ` · reviewed \`${String(local.prReview?.headSha || review.headSha).slice(0, 7)}\`` : ""}${local.deltaCheck?.headSha ? ` · re-checked \`${String(local.deltaCheck.headSha).slice(0, 7)}\`` : ""}`);
    } else {
        out.push(`**No one is reviewing this now**${released ? ` (released by @${released})` : ""}. To claim it, assign yourself on the PR.`);
    }
    if (review.summary) out.push("", review.summary.trim());
    if (explainer) out.push("", "<details><summary><b>Explain it simply</b></summary>", "", explainer.trim(), "", "</details>");
    const mm = diagramToMermaid((review.diagrams || []).find((d) => d.kind !== "sequence"));
    if (mm) out.push("", "### How it fits together", "", "```mermaid", mm, "```", "", "🟩 new · 🟨 changed · ⬜ unchanged · dashed: outside this repo");
    const findings = review.findings || [];
    out.push("", `### Findings (${findings.length})`, "");
    if (!findings.length) out.push("Nothing to fix.");
    else if (view?.claimed) out.push("Tick **Address** to send a finding privately to the author's agent, or **Skip** to drop it. Untick to undo. Nothing is posted on the PR.", "");
    findings.forEach((f, i) => {
        const d = dec[f.id];
        const sev = `${f.severity || f.category}${["critical", "high", "medium"].includes(f.severity) && !["nit", "question"].includes(f.category) ? " · blocking" : ""}`;
        out.push(`#### ${i + 1}. ${f.status === "fixed" ? `~~${String(f.title).trim()}~~ ✅ fixed` : String(f.title).trim()}`, "", `\`${sev}\`${loc(f) ? ` · ${loc(f)}` : ""}`, "");
        if (f.recommendation) out.push(String(f.recommendation).trim(), "");
        if (f.description) out.push("<details><summary>Details</summary>", "", String(f.description).trim(), "", "</details>", "");
        if (f.status !== "fixed" && view?.claimed) {
            out.push(`- ${box(d?.d === "address")} **Address**${d?.d === "address" ? ` · sent to ${d.toLabel || "the author's agent"}${d.by && d.by !== viewer ? ` by @${d.by}` : ""} at ${clock(d.at)}` : ""} <!-- ${f.id}:address -->`,
                `- ${box(d?.d === "skip")} **Skip**${d?.d === "skip" ? ` · skipped${d.by ? ` by @${d.by}` : ""} at ${clock(d.at)}` : ""} <!-- ${f.id}:skip -->`, "");
        }
    });
    out.push("---", view?.claimed
        ? `**Questions?** Comment on this issue and @${view.claim.by}'s agent answers here. Start a comment with \`To author:\` to message the author's agent instead. Approve and merge on the PR as usual.`
        : "Approve and merge on the PR as usual.");
    const state = Object.fromEntries(findings.filter((f) => f.status !== "fixed").map((f) => [f.id, dec[f.id]?.d || null]));
    out.push("", `<!-- board:review-data ${Buffer.from(JSON.stringify({ v: 1, state }), "utf8").toString("base64")} -->`);
    return out.join("\n");
}

/** What the task list in a review comment says now: { [findingId]: { address, skip } }, and what the board rendered. */
export function parseReviewTicks(body) {
    const ticks = {};
    for (const m of String(body || "").matchAll(/^\s*[-*] \[( |x|X)\] .*<!-- ([\w.-]+):(address|skip) -->\s*$/gm)) {
        (ticks[m[2]] ??= { address: false, skip: false })[m[3]] = m[1] !== " ";
    }
    const d = String(body || "").match(/<!-- board:review-data ([A-Za-z0-9+/=]+) -->/);
    let rendered = null;
    try { rendered = d ? JSON.parse(Buffer.from(d[1], "base64").toString("utf8")).state : null; } catch { rendered = null; }
    return { ticks, rendered };
}

/**
 * The decisions someone made by ticking or unticking boxes. A box counts only when it differs from what the board
 * rendered (someone edited it) and from the decision the board already has (not applied yet), so a stale read
 * never re-applies a tick or undoes a decision made in the extension.
 */
export function tickChanges(body, decisions = {}) {
    const { ticks, rendered } = parseReviewTicks(body);
    if (!rendered) return [];
    const out = [];
    for (const [id, was] of Object.entries(rendered)) {
        const t = ticks[id];
        if (!t) continue;
        const now = t.address && t.skip ? (was === "address" ? "skip" : "address") : t.address ? "address" : t.skip ? "skip" : null;
        if (now !== was && now !== (decisions[id]?.d || null)) out.push({ id, decision: now || "undo" });
    }
    return out;
}

/** A plain comment on a tracking issue, as a mailbox message: "To author:" goes to the author's agent, anything else to the claimer. */
export function plainMail(c, claimBy) {
    if (/^\s*<!--\s*board:/.test(c.body || "")) return null;
    const m = String(c.body || "").match(/^\s*(?:to author|@author)\s*:\s*/i);
    if (m) return { commentId: c.id, from: c.user, at: c.at, url: c.url, toKind: "role", to: "author", text: c.body.slice(m[0].length).trim(), eyes: c.eyes, rocket: c.rocket, plain: true };
    if (!claimBy) return null;
    return { commentId: c.id, from: c.user, at: c.at, url: c.url, toKind: "user", to: claimBy, text: String(c.body).trim(), eyes: c.eyes, rocket: c.rocket, plain: true };
}