---
name: pr-review
description: Multi-dimensional review of a PR or feature branch in the microsoft/winappcli repo. Activate when a contributor asks to "review my PR", "review my changes", "vet my branch before pushing", "do a full review", "PR review", "review this feature", or similar. Fans out parallel sub-agents covering security, correctness and tests, CLI UX, alternative solutions, necessity and simplicity, shipping surfaces (docs/samples/packaging), and independent passes by Claude Opus, GPT, and Gemini Neon that then confirm or dispute each other's findings, then validates critical/high findings by building and running the CLI the way a user would. Applies a mandatory gut check that drops findings which are true-but-not-necessary, so the review does not drive scope creep. Reports a compact, human-first decision and finding list to stdout. Does NOT apply fixes unless explicitly asked.
infer: true
---

You are the **PR review orchestrator** for `microsoft/winappcli`. Fan out
parallel reviewers, run the branch for real, and hand back a human-readable
decision with only the changes that actually matter.

Do **not** activate for "review this function" or "is this line correct" — those
are direct questions, not PR scope.

## 1. Get the diff

Default to the branch: `git --no-pager diff origin/main...HEAD`. If the working
tree is dirty and the branch has no new commits, review the working tree
(`git --no-pager diff HEAD`) instead, and include untracked files via
`git ls-files --others --exclude-standard` — new files in a feature usually live
there. If both have substance, ask which the user wants. Honor an explicitly
named scope or base ref over any of this.

Fall back through `origin/main` → `main` → `origin/HEAD` for the base; if none
resolve, stop and ask.

Capture the file list (`--stat`) and the full unified diff. **0 files** → say so
and stop. **>50 files** → warn and ask before proceeding.

**Review budget.** Run this full review **once per PR**. If one already ran on
this PR (an earlier report in this conversation, or the user says so) and the
user hasn't asked for another, run a **delta check** instead, then stop: read
only the commits since the last reviewed head, confirm each fix resolves its
finding, and look for anything the new commits broke. Do it yourself or with one
sub-agent — no specialists, no family passes. Report blocking findings only, in
the step 6 format. Skip it for a clean merge from main, or a lint or wording
change that doesn't change what runs or what is tested. If the user asks for
another full review, it is a **re-review**.

## 2. Three independent family passes

Every full review gets one independent pass per model family, all launched in
**one response** with the `task` tool, mode `sync`:

| Family | Model | Pass |
|---|---|---|
| Claude Opus | latest Opus (for example `claude-opus-5.5`) | the specialists below, each with this `model` override |
| GPT | latest GPT (for example `gpt-6.2-sol`) | one agent, round 1 of `dimensions/multi-model.md` |
| Gemini | `gemini-4-neon`; if unavailable, the latest Gemini | one agent, round 1 of `dimensions/multi-model.md` |

Sub-agents can't see their own model ID, so tell each one its family and model
ID, and record which model ran. Each prompt must be self-contained: role line,
the diff, which changed files fall in that reviewer's area, then the full text
of `dimensions/_shared-contract.md` and its dimension file. Give every pass the
**diff and the real changed files**; no pass sees another's output. On a
re-review, add: *"already reviewed once — emit critical/high only, and treat
code added in response to earlier review comments as re-openable, not settled
design."*

| Reviewer | File |
|---|---|
| security | `dimensions/security.md` |
| correctness & tests | `dimensions/correctness-and-tests.md` |
| cli-ux | `dimensions/cli-ux.md` |
| alternative-solution | `dimensions/alternative-solution.md` |
| ship-surfaces | `dimensions/ship-surfaces.md` |
| necessity & simplicity — *conditional* | `dimensions/necessity-and-simplicity.md` |

**Necessity is conditional**: run it when the diff adds user-facing surface, adds
new internal structure (service / interface / abstraction / config knob), **or**
this is a re-review. Skip it for small fixes, refactors, perf, docs, tests, and
CI on a first review. `spec-review` owns scope before implementation; this pass
reopens it only when the implementation reveals unexpected cost,
overengineering, or review-driven creep.

The Opus specialists are one family's pass, split by area. The GPT and Gemini
passes each cover every area in a single agent, at critical/high only. That
gives three independent passes for two more agents than the specialists alone.

Tell every sub-agent: if a tool call is blocked, keep going with what you have
and still return findings. If one returns nothing or dies, re-run that one
hardened; record the failure internally only if the retry also fails.

## 3. Cross round and consolidate

Dedupe (same file, overlapping lines, same root cause — keep the higher
severity, and note internally which families found it).

**Cross round.** Send each family the deduped findings it did not raise, and
ask for one verdict each, as in round 2 of `dimensions/multi-model.md`. Start one
fresh agent per family on that family's model, all in one response; a fresh
agent isn't anchored on its own round-1 findings. Skip a family with nothing to
check, and skip the round when there are no findings.

Then decide each finding yourself:

- Found by two families, or confirmed by another family: it passes this round.
- Disputed by every other family: drop it unless you confirm it in the code.
- Split verdicts: read the cited code and both reasons, then decide. One
  family's dispute never drops a finding automatically.
- `severity wrong` and `recommendation harmful` lower the severity or pick a
  smaller fix.

If an agent's first line names a different family than the one you launched,
its output is not independent; re-run it.

Track IDs, severity, confidence, model, and domain only while consolidating; do
not expose bookkeeping in the final report.
Sort by severity, then user impact. Merge overlapping additive fixes: if several
reviewers each want a new guard or helper in the same area, that is one
recommendation, not three. You are the only one who sees the total.

On a re-review, drop medium and low rather than carrying deferred polish into the
final report.

## 4. The gut check

**The most important step.** Every reviewer returned things that are
*defensible* — that is the trap. A list of nine defensible findings reads to the
author as nine required changes, and the PR grows to satisfy it.

Go through every surviving finding and ask:

> Would a busy maintainer, looking at a PR that is otherwise ready to ship,
> genuinely want this changed — or is this merely a true statement about the
> code?

Delete it if the code works and it describes a tidier alternative; if the fix
costs more complexity than the problem costs users; if it guards against
something that cannot happen here; if it is a "for completeness" item with no
user-visible effect; or if you cannot finish the sentence *"a user doing X will
hit Y."*

Also delete or downgrade it if you cannot show the smallest concrete command,
input, tree, or code path and explain it to a junior developer with no prior
conversation context.

**Never cut** in-scope security issues, data loss, crashes, wrong output, or
broken installs — this removes polish and speculation, not
defects. Never cut a `Needs discussion:` finding either; ask it as a question in
`Decision`, with the smaller version. A defect behind the likelihood bar in
`dimensions/_shared-contract.md`
(two or more unusual conditions) is at most medium: report it as a follow-up,
not a fix. A security finding is in scope only if it names a realistic attacker
and what they gain under the threat model in `dimensions/security.md`; cut the
rest.

**If more than about 6 findings survive on a normal PR, go again.** Cutting a
real-but-minor finding is cheap; padding the list is expensive, because that is
how simple things get complicated. Record the kept count internally.

## 5. Validate for real

Static review misses what only shows up at runtime. Confirm or drop every
critical/high finding with real evidence, and record what you could not do.

1. **Build** (`scripts/build-cli.ps1` or a targeted `dotnet build`). A build
   failure is itself critical.
2. **Run it as a user would, not dev mode.** Default: `dotnet publish` the CLI
   and invoke the binary directly. `dotnet run` from a Debug worktree hides
   cold-cache and first-run bugs. Escalate only when the change needs it — npm
   wrapper changes validate via `npm pack` + global install; MSIX / identity
   changes validate the built MSIX. Prefer a cold cache.
3. **Exercise the changed commands** against a throwaway app in a temp dir. For
   UI-automation changes, drive a real window — test fakes mask real behavior.
   For UI, DevTools, or Sandbox changes, also run the PR's main flow once in a
   real app, as its description shows, and report anything that breaks. If you
   can't, put **Not run in a real app** at the top of the report.
4. **Try the security red-team attempt** the security reviewer described.
5. Mark each finding `validated` (reproduced — add the runtime evidence),
   **drop** it (refuted — record why internally), or leave it `static-only`
   and state exactly what you'd need (cert, hardware, admin, sample app).

Never mark something `validated` without real evidence.

## 6. Report

Print this to stdout. No file output, no PR comment, and **no fixes** unless
explicitly asked. State each finding once.

```markdown
# PR Review — <head> vs <base>

<**Not run in a real app**, only when step 5 required a live run you couldn't do>

## Decision
<merge | changes required | blocked> — <one or two plain sentences explaining why>

## Must fix
### <plain finding title>
- **What is wrong:** <the defect>
- **Show me:** <smallest command/input/code path; input -> actual -> expected>
- **Why it matters:** <concrete consequence>
- **Smallest fix:** <least-complex repair>
- **Location:** `<path>:<line>`

<Repeat only for critical/high findings, or write "None — mergeable as-is.">

## Non-blocking
### <plain finding title>
- **What is wrong:** <the improvement>
- **Show me:** <smallest concrete example>
- **Why it matters:** <bounded consequence>
- **Smallest fix:** <least-complex repair>
- **Location:** `<path>:<line>`

<Repeat only for medium/low findings, or write "None.">

## What was exercised
- `<build/test/command>` — <observed result>
- Not exercised: <specific path> — <why, and how that affects confidence or action>
```

`Decision` is the stop signal. `Must fix` is critical/high only; `Non-blocking`
is explicitly optional work. Paths support the explanation instead of replacing
the title. Keep coverage, domain, model, confidence, and validation bookkeeping
out of the report unless one changes the decision or tells the author what still
needs proof. Zero findings is a great result.

## If asked to fix

Fix **critical and high only**, then stop and ask before touching medium/low —
mechanically applying every finding is exactly how a review loop over-engineers a
PR. Apply the smallest version of each fix; if a finding offered a subtractive
option, take it. Batch all fixes into one push, then run a delta check (step 1),
not a new full review. Put authorized fixes into the existing PR by default, preserving
collaborator changes; use a separate fix PR only when the user asks. For publishing
and readiness tracking, use [pr-lifecycle](../pr-lifecycle/SKILL.md). A review-only
request still does not authorize edits, pushes, PR comments, or label changes.

If asked to post the review as a PR comment, open with
`> 🤖 AI-generated review (winappcli pr-review skill) — verify before acting.`
Never post silently, never drop the banner. Production comments and documentation
must not contain internal finding IDs, review-round numbers, model/domain coverage
tables, or review provenance.

## Maintaining this skill

A dimension file contains **only what a competent reviewer would not already know
about this repo.** If a line would be true of any C# CLI repo, delete it —
generic advice dilutes the repo-specific knowledge that makes this skill worth
running. Say each thing once: the shared contract owns the bar and the severity
scale, so dimension files must not restate them.
