<!-- winapp-reviewer v1 -->
### 🤖 AI review · ✅ No blocking findings
**Next →** A maintainer can approve.

<sub>Reviewed `ceacfc7` · re-checked the changes since `1851475` · AI-generated, maintainers decide</sub>

This PR adds an issue validator. When a maintainer adds the `auto-validate` label to a bug report, the validator runs the report's repro steps on the reporter's winapp release and on the latest `main` build. Then `github-actions[bot]` posts one comment and sets labels. The three blocking problems from the last review are fixed. On `ceacfc7`, the PR's own scripts were run with a fake `gh` (the GitHub CLI): a re-run now edits only the bot's comment, a failed run posts nothing, and the agent's `ui` tool refuses clicks and keys. Seven minor findings are still open, and none of them blocks merging.

<details><summary>Since the last review (`1851475` → `ceacfc7`)</summary>

The new commits change four things. `Get-IssueComments` and the router's `Get-All` now return one comment per item. The agent's `ui` tool can now only read windows (`-ReadOnlyUi`). `publish.ps1` now refuses to post when the validate job failed or `meta.json` has `infra_error`. The tests add a three-comment issue, a failed run, a broken setup and a router case.

| Earlier finding | Status |
|---|---|
| F1 · A re-run after the author's reply can't update the bot's comment | ✅ fixed: the PR's `publish.ps1`, given comments 101 (reporter), 102 (bot) and 103 (reporter), now sends `PATCH …/comments/102` only ([`Validator.psm1:66`](https://github.com/microsoft/winappCli/blob/ceacfc7c0737b3ee8854f930ed02266e11e6ccf0/.github/issue-validator/lib/Validator.psm1#L66), [`router.ps1:20`](https://github.com/microsoft/winappCli/blob/ceacfc7c0737b3ee8854f930ed02266e11e6ccf0/.github/issue-validator/router.ps1#L20)) |
| F2 · An issue's steps can run as the runner's admin account through the agent's UI tool | ✅ fixed: with `-ReadOnlyUi`, `send-keys`, `click`, `invoke`, `set-value` and `focus` are refused, and only read commands run ([`rv-mcp.ps1:72`](https://github.com/microsoft/winappCli/blob/ceacfc7c0737b3ee8854f930ed02266e11e6ccf0/.github/ai-review/review/host/rv-mcp.ps1#L72), [`issue-validator.yml:373`](https://github.com/microsoft/winappCli/blob/ceacfc7c0737b3ee8854f930ed02266e11e6ccf0/.github/workflows/issue-validator.yml#L373)) |
| F3 · A failed validation run still posts its verdict and labels | ✅ fixed: a `failure` result or `infra_error` → "not posted". The attempt is recorded and the issue goes back to maintainers ([`publish.ps1:52`](https://github.com/microsoft/winappCli/blob/ceacfc7c0737b3ee8854f930ed02266e11e6ccf0/.github/issue-validator/publish.ps1#L52-L55)) |
| F4 · Inline code with `<...>` shows `&lt;` | still open: the sanitizer is unchanged |
| F5 · The bot's comment can carry any outside link | still open: the sanitizer is unchanged |
| F6 · Removing `needs-author-response` leaves `stale` behind | still open: the label logic is unchanged |
| F7 · The `probe` action checks 12 hard-coded models | still open: the `probe` job is unchanged |
| F8 · "(your version)" when no version was named | still open: `prompt.md` is unchanged |
| F9 · Question: should the bot add `needs-author-response` at all? | still open: the design is unchanged |
| F10 · If `fetch` fails on an author reply, nobody gets the issue back | still open: `post` still needs a successful `fetch` |

**F1, re-run after the author's reply:**
![The PR's publish.ps1 now edits only comment 102](https://github.com/microsoft/winappCli/blob/ce2d0d99546d22b917951dafe5fa5e158530e04f/pr-1601/ceacfc7-52859918166/r1-finding-1.png?raw=true)

**F2, the agent's ui tool:**
![send-keys, click, invoke and focus are refused](https://github.com/microsoft/winappCli/blob/ce2d0d99546d22b917951dafe5fa5e158530e04f/pr-1601/ceacfc7-52859918166/r1-finding-2.png?raw=true)

**F3, failed run or broken setup:**
![Failed run and infra_error are not posted](https://github.com/microsoft/winappCli/blob/ce2d0d99546d22b917951dafe5fa5e158530e04f/pr-1601/ceacfc7-52859918166/r1-finding-3.png?raw=true)
</details>

#### Findings
<sub>Maintainers: tick 👍 / 👎 / 😕 under a finding to rate it. Ratings help tune the reviewer.</sub>

None blocking ✅

<details><summary>⚪ 7 minor findings</summary>

- Inline code with `<...>` shows `&lt;` in the bot's comment. The PR's sanitizer was run on two inputs: `` `Task&lt;int> RunAsync()` `` came out as `` `Task&lt;int> RunAsync()` ``, and `` `&lt;Application>` `` came out as `` `&lt;Application>` ``. Names like `Style`, `Image` and `Source` are escaped even inside fenced code blocks. Skip the tag-allowlist escape inside code and keep the other defenses. [`Validator.psm1:147`](https://github.com/microsoft/winappCli/blob/ceacfc7c0737b3ee8854f930ed02266e11e6ccf0/.github/issue-validator/lib/Validator.psm1#L147) <!-- finding F4 -->
  - [ ] 👍 useful <!-- wr-rate 4 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 4 down -->
  - [ ] 😕 unsure <!-- wr-rate 4 unsure -->
- The bot's comment can carry any outside link. When run, the sanitizer passes `[Download the patched build](https://evil.example/winapp-fixed.zip)` unchanged, so a prompt-injected issue could get github-actions[bot] to recommend it. Defang links outside `github.com/microsoft/winappCli/` and add one Pester case. [`Validator.psm1:128`](https://github.com/microsoft/winappCli/blob/ceacfc7c0737b3ee8854f930ed02266e11e6ccf0/.github/issue-validator/lib/Validator.psm1#L128) <!-- finding F5 -->
  - [ ] 👍 useful <!-- wr-rate 5 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 5 down -->
  - [ ] 😕 unsure <!-- wr-rate 5 unsure -->
- Removing `needs-author-response` leaves `stale` behind. The stale job only looks at issues with `needs-author-response`, so an issue marked `stale` before the author replied keeps `stale` forever. Remove both labels together, as `label-needs-author.js` already does for PRs. [`Validator.psm1:234`](https://github.com/microsoft/winappCli/blob/ceacfc7c0737b3ee8854f930ed02266e11e6ccf0/.github/issue-validator/lib/Validator.psm1#L234) <!-- finding F6 -->
  - [ ] 👍 useful <!-- wr-rate 6 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 6 down -->
  - [ ] 😕 unsure <!-- wr-rate 6 unsure -->
- The `probe` action checks 12 hard-coded models, and each check can cost up to 30 credits. Nothing reads the result, and the list can drift from `config.json`. Probe only `lead_model` and `cross_model`, or drop the job. [`issue-validator.yml:179`](https://github.com/microsoft/winappCli/blob/ceacfc7c0737b3ee8854f930ed02266e11e6ccf0/.github/workflows/issue-validator.yml#L179) <!-- finding F7 -->
  - [ ] 👍 useful <!-- wr-rate 7 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 7 down -->
  - [ ] 😕 unsure <!-- wr-rate 7 unsure -->
- The comment says "(your version)" even when the reporter named no version. In that case `fetch.ps1` falls back to the latest release, but the comment template still says "(your version)" and the image says "(reported version)". Fill in "(latest release)" when `facts.release.why` says it fell back. [`prompt.md:75`](https://github.com/microsoft/winappCli/blob/ceacfc7c0737b3ee8854f930ed02266e11e6ccf0/.github/issue-validator/prompt.md#L75) <!-- finding F8 -->
  - [ ] 👍 useful <!-- wr-rate 8 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 8 down -->
  - [ ] 😕 unsure <!-- wr-rate 8 unsure -->
- Question: should the bot add `needs-author-response` at all? That label starts the stale auto-close, and the handoff job, `-Handoff`, `Test-BotAddedNeedsAuthor` and `Get-HandoffChanges` all exist to undo it. `auto-triage: needs info` already says "waiting on the author". A maintainer could add `needs-author-response` when they want the stale clock. [`Validator.psm1:232`](https://github.com/microsoft/winappCli/blob/ceacfc7c0737b3ee8854f930ed02266e11e6ccf0/.github/issue-validator/lib/Validator.psm1#L232) <!-- finding F9 -->
  - [ ] 👍 useful <!-- wr-rate 9 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 9 down -->
  - [ ] 😕 unsure <!-- wr-rate 9 unsure -->
- If `fetch` fails on an author reply, nobody gets the issue back. `post` needs a successful `fetch`, so the handoff to `needs-maintainer-response` never runs. Follow-up: run the existing handoff when `fetch` fails on an author-update run. [`issue-validator.yml:432`](https://github.com/microsoft/winappCli/blob/ceacfc7c0737b3ee8854f930ed02266e11e6ccf0/.github/workflows/issue-validator.yml#L432) <!-- finding F10 -->
  - [ ] 👍 useful <!-- wr-rate 10 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 10 down -->
  - [ ] 😕 unsure <!-- wr-rate 10 unsure -->
</details>

#### What changed in the code
<sub>From the review of `1851475` · this push didn't change the components or flow, only fixed three bugs inside them</sub>
<sub>🆕 new · ✏️ changed · 🗑️ removed · no tag = unchanged</sub>

```mermaid
flowchart LR
  subgraph BEFORE["Before · main"]
    direction TB
    b_issue["Bug report"] --> b_maint["Maintainer<br/>reproduces by hand"]
    b_rv["AI reviewer workflow"] --> b_host["ai-review host scripts<br/>(side users, rvtools)"]
  end
  subgraph AFTER["After · this PR"]
    direction TB
    a_issue["Bug report"] --> a_label["🆕 auto-validate label"]
    a_label --> a_wf["🆕 Issue validator workflow<br/>route · fetch · validate · post"]
    a_wf --> a_host["✏️ ai-review host scripts<br/>-BuildNames release, main"]
    a_wf --> a_agent["🆕 Copilot agent<br/>runs the issue's steps"]
    a_agent --> a_pub["🆕 publish.ps1<br/>sanitizer, labels, state footer"]
    a_pub --> a_comment["🆕 One bot comment<br/>+ auto-triage labels"]
    a_rv["AI reviewer workflow"] --> a_host
  end
  BEFORE ~~~ AFTER
  classDef new stroke:#2da44e,stroke-width:3px
  classDef chg stroke:#d4a72c,stroke-width:3px
  classDef del stroke:#cf222e,stroke-width:2px,stroke-dasharray:6 4
  class a_label,a_wf,a_agent,a_pub,a_comment new
  class a_host chg
```

<details><summary><b>How it flows</b> · 🆕 a maintainer's auto-validate label starts the check · 🆕 the agent runs the issue's steps on both builds · 🆕 the bot posts one comment and labels · 🆕 the author's reply re-runs it</summary>

**Before · main**

```mermaid
sequenceDiagram
  participant R as Reporter
  participant I as Issue
  participant M as Maintainer
  R->>I: files a bug report
  M->>I: reads it
  M->>M: installs the reported version and main, tries the steps by hand
  M->>I: comments and sets labels
```

**After · this PR**

```mermaid
sequenceDiagram
  participant R as Reporter
  participant I as Issue
  participant M as Maintainer
  participant W as Issue validator workflow
  participant A as Copilot agent (Windows runner)
  R->>I: files a bug report
  M->>I: 🆕 adds auto-validate
  I->>W: 🆕 route + fetch (issue, release build, main build)
  W->>A: 🆕 run the issue's steps as side users on both builds
  A->>W: 🆕 comment.md + meta.json
  W->>I: 🆕 post sanitized comment, set auto-triage labels
  R->>I: 🆕 replies while "needs info" → re-run (max 5)
```
</details>

<details><summary><b>💡 Explain it simply</b></summary>

Today a maintainer has to install winapp and try every bug report's steps by hand. With this PR, a maintainer adds the `auto-validate` label, and a GitHub Actions workflow does that work on a throwaway Windows machine. It runs the steps on the version the reporter used and on the latest `main` build, then posts one comment and labels that say what happened and who acts next. The issue text comes from anyone, so the workflow tries to keep it boxed in: the steps run as separate low-privilege Windows users, and the comment is cleaned before posting. The blocking findings: a re-run after the author's reply can't update the comment, the UI tool can still act as the admin account, and a broken run can still post a verdict.
</details>

#### Before → after · recorded live
<sub>Only on this PR (`ceacfc7`), because `main` hasn't changed: the PR's own `publish.ps1`, `router.ps1` and `rv-mcp.ps1` run with a fake `gh` and a stub `winapp ui`</sub>

**After · this PR · portable exe**

[![After · this PR · portable exe: Terminal on the PR head: F1 re-run with 3 comments patches only comment 102; F3 failed run and infra_error are not posted; router finds the trigger label's actor; F2 ui tool with -ReadOnlyUi refuses send-keys/click/invoke/focus](https://github.com/microsoft/winappCli/blob/ce2d0d99546d22b917951dafe5fa5e158530e04f/pr-1601/ceacfc7-52859918166/r1-after.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/ce2d0d99546d22b917951dafe5fa5e158530e04f/pr-1601/ceacfc7-52859918166/r1-after.mp4?raw=true)
<sub>▶ [Full recording (MP4, 35 s)](https://github.com/microsoft/winappCli/blob/ce2d0d99546d22b917951dafe5fa5e158530e04f/pr-1601/ceacfc7-52859918166/r1-after.mp4?raw=true)</sub>

<details><summary>Earlier: Before → after · recorded live · `1851475` (full review)</summary>

⏸️ Not run: nothing a winapp user runs or sees changes. This PR adds a GitHub workflow and its scripts, and both builds behave the same. The checks below cover what could be run on this machine.
</details>

#### Tested live (things CI doesn't check)
| | Portable exe | MSIX install |
|---|---|---|
| Re-run after the author's reply edits only the bot's comment (comments 101 reporter, 102 bot, 103 reporter → `PATCH …/comments/102`) | ✅ | – |
| A failed validate job is not posted: the attempt is recorded on comment 102 and `needs-author-response` is swapped for `needs-maintainer-response` | ✅ | – |
| `infra_error` in `meta.json` is not posted | ✅ | – |
| Router, reason=labeled: finds who added the trigger label among several label events and checks only that person's permission | ✅ | – |
| Agent `ui` tool with `-ReadOnlyUi`: `list-windows`/`get-value` run; `send-keys`, `click`, `invoke`, `set-value`, `focus`, `record` are refused | ✅ | – |

<sub>These are workflow scripts, not part of the winapp exe or MSIX. They were run with PowerShell 7.6 as the test user, from the files at `ceacfc7`. The MSIX was not re-tested, because these commits don't touch packaging.</sub>

<details><summary>Earlier: Tested live (things CI doesn't check) · `1851475` (full review)</summary>

| | Portable exe | MSIX install |
|---|---|---|
| `winapp --version` runs on `main` and on this PR (no product change) | ✅ | ✅ |
| A re-run after the author's reply edits only the bot's comment (PR's `publish.ps1`, 3 comments on the issue) | ❌ | – |
| The PR's comment sanitizer keeps inline code like `Task<int>` intact | ❌ | – |
| The PR's comment sanitizer removes or defangs links to outside sites | ❌ | – |
| The validator workflow end to end (needs GitHub events and tokens) | – | – |
</details>
