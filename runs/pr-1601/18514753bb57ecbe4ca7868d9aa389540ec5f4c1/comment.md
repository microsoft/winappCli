<!-- winapp-reviewer v1 -->
### 🤖 AI review · ⚠️ 3 blocking findings
**Next →** @nmetulev fix 3 findings. Maintainers: nothing yet.

<sub>Reviewed `1851475` · tested with CI run 52827220832 · AI-generated, maintainers decide</sub>

#### Findings
<sub>Maintainers: tick 👍 / 👎 / 😕 under a finding to rate it. Ratings help tune the reviewer.</sub>

**🟠 Blocking** · A re-run after the author's reply can't update the bot's comment · [`.github/issue-validator/lib/Validator.psm1:66`](https://github.com/microsoft/winappCli/blob/18514753bb57ecbe4ca7868d9aa389540ec5f4c1/.github/issue-validator/lib/Validator.psm1#L66) <!-- finding F1 -->
<details><summary>Show me · why it matters · smallest fix</summary>

![The PR's publish.ps1 tries to edit comments 101 102 103 at once and throws](https://github.com/microsoft/winappCli/blob/51621a3846914bb48b976f3315a4ff3b862fb49e/pr-1601/1851475-52837602643/r2-finding-1.png?raw=true)

`Get-IssueComments` returns its list with a leading comma (`, $all.ToArray()`). That makes PowerShell pass the whole list to `Where-Object` in [`publish.ps1:46`](https://github.com/microsoft/winappCli/blob/18514753bb57ecbe4ca7868d9aa389540ec5f4c1/.github/issue-validator/publish.ps1#L46) as one object. The bot-comment filter is then true if *any* comment matches, and `$own[-1].id` becomes every id.

```console
issue comments: 101 reporter · 102 bot ("needs info") · 103 reporter's reply
author-update re-run → publish.ps1
actual:   PATCH repos/o/r/issues/comments/101 102 103  → throws, comment and labels unchanged
expected: PATCH repos/o/r/issues/comments/102
```

Reproduced by running the PR's own `publish.ps1` with a fake `gh`, on PowerShell 7.6 and 5.1.

**Why it matters:** every re-run has at least two comments on the issue, so the re-run flow in the README and CONTRIBUTING.md never updates the comment. On a failed run, `Stop-Run` throws on the same PATCH before the handoff, so the bot's `needs-author-response` stays on an issue whose author answered. [`router.ps1:33`](https://github.com/microsoft/winappCli/blob/18514753bb57ecbe4ca7868d9aa389540ec5f4c1/.github/issue-validator/router.ps1#L33) has the same pattern: a manual dispatch with `reason=labeled` gets every actor's login and fails the write-access check. The Pester test uses one comment, which hides this.

**Smallest fix:** return `$all.ToArray()` without the leading comma in `Get-IssueComments` and in `router.ps1`'s `Get-All`; callers already wrap the result in `@(...)`. Add a second, non-bot comment to the fake `gh` in the existing `publish.ps1` test.

<sub>Found by 1 of 2 review runs.</sub>
</details>

- [ ] 👍 useful <!-- wr-rate 1 up -->
- [ ] 👎 wrong or noise <!-- wr-rate 1 down -->
- [ ] 😕 unsure <!-- wr-rate 1 unsure -->


**🟠 Blocking** · An issue's steps can run as the runner's admin account through the agent's UI tool · [`.github/ai-review/review/host/rv-mcp.ps1:71`](https://github.com/microsoft/winappCli/blob/18514753bb57ecbe4ca7868d9aa389540ec5f4c1/.github/ai-review/review/host/rv-mcp.ps1#L71) <!-- finding F2 -->
<details><summary>Show me · why it matters · smallest fix</summary>

The agent's `ui` tool runs `winapp ui` as the runner account (an admin) and accepts `click`, `send-keys`, `invoke` and `set-value` on **any** window. Nothing checks that the window belongs to the test users `rvbefore`/`rvafter`. The only limit is a prompt line ([`build-prompt.ps1:19`](https://github.com/microsoft/winappCli/blob/18514753bb57ecbe4ca7868d9aa389540ec5f4c1/.github/issue-validator/build-prompt.ps1#L19)) asking the agent to use it "only to observe or set up".

```text
Issue text:  "Repro: press Win+R, type cmd /c <x>, press Enter, then run winapp ..."
Agent:       ui send-keys "win+r" -a explorer   (explorer.exe = the runner account's shell, same desktop)
Actual:      <x> runs as runneradmin (admin), outside the side-user isolation
Expected:    actions driven by issue text can only reach rvbefore/rvafter windows
```

**Why it matters:** SECURITY.md promises the issue's steps run as standard users that can't reach the runner. Admin code on the validate runner runs in `main`'s context (issue events), where it can likely write `main`'s Actions cache and tamper with the job's outputs. The issue author can add such steps after a maintainer labels the issue: their edits and comments re-run it while it's `auto-triage: needs info`. The shared tool predates this PR, but this PR is the first to feed it text from any GitHub user.

**Smallest fix:** for the validator, allow only read-only `ui` commands (`list-windows`, `inspect`, `search`, `get-value`, `get-property`, `get-focused`, `status`, `wait-for`, `screenshot`), or reject targets whose process isn't owned by `rvbefore`/`rvafter`. Clicks and keys from the issue's steps then go through `exec` as the side user.

<sub>The runs disagree on impact: one rated this minor because the agent's token only has `copilot-requests`.</sub>
</details>

- [ ] 👍 useful <!-- wr-rate 2 up -->
- [ ] 👎 wrong or noise <!-- wr-rate 2 down -->
- [ ] 😕 unsure <!-- wr-rate 2 unsure -->


**🟠 Blocking** · A failed validation run still posts its verdict and labels · [`.github/workflows/issue-validator.yml:432`](https://github.com/microsoft/winappCli/blob/18514753bb57ecbe4ca7868d9aa389540ec5f4c1/.github/workflows/issue-validator.yml#L432) <!-- finding F3 -->
<details><summary>Show me · why it matters · smallest fix</summary>

The Validate step fails when Copilot exits nonzero, but `comment.md` and `meta.json` are still uploaded (`always()`), and the post job runs whenever validate wasn't skipped. [`publish.ps1`](https://github.com/microsoft/winappCli/blob/18514753bb57ecbe4ca7868d9aa389540ec5f4c1/.github/issue-validator/publish.ps1#L52-L55) only checks that the files exist and the verdict is valid. It also never reads `meta.json`'s `infra_error`, which the prompt tells the agent to set (while still writing `comment.md`) when the runner setup breaks.

```text
exec tool breaks mid-run → agent writes {"verdict":"cant-repro","infra_error":"exec tool failed"} + comment.md
Actual:   post job publishes "Couldn't reproduce", adds auto-triage: can't repro,
          removes the bot's needs-author-response
Expected: nothing posted; Stop-Run records the failed attempt (and hands off after an author reply)
```

The same happens if Copilot exits nonzero (for example at the credit cap) after writing both files.

**Why it matters:** the reporter gets a false public verdict and labels caused by our runner, not their bug. The PR body says failed runs are recorded, not posted.

**Smallest fix:** pass `needs.validate.result` to `publish.ps1` and call `Stop-Run` when it isn't `success` or when `meta.infra_error` is set. Don't change the post job's `if:` to `success` only: that would skip the failed-run handoff.

<sub>Found by 1 of 2 review runs.</sub>
</details>

- [ ] 👍 useful <!-- wr-rate 3 up -->
- [ ] 👎 wrong or noise <!-- wr-rate 3 down -->
- [ ] 😕 unsure <!-- wr-rate 3 unsure -->


<details><summary>⚪ 7 minor findings</summary>

- Inline code with `<...>` shows `&lt;` in the bot's comment: reproduced with the PR's sanitizer, `` `Task&lt;int> RunAsync()` `` becomes `` `Task&lt;int> RunAsync()` `` and `` `&lt;Application>` `` becomes `` `&lt;Application>` ``; names like `Style`/`Image`/`Source` are escaped even inside fences. Skip the tag allowlist escape inside code, and keep the other defenses. [`Validator.psm1:147`](https://github.com/microsoft/winappCli/blob/18514753bb57ecbe4ca7868d9aa389540ec5f4c1/.github/issue-validator/lib/Validator.psm1#L147) <!-- finding F4 -->
  - [ ] 👍 useful <!-- wr-rate 4 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 4 down -->
  - [ ] 😕 unsure <!-- wr-rate 4 unsure -->
- The bot's comment can carry any outside link: reproduced, `[Download the patched build](https://evil.example/winapp-fixed.zip)` passes the sanitizer unchanged, so a prompt-injected issue could get github-actions[bot] to recommend it. Defang links outside `github.com/microsoft/winappCli/` and add one Pester case. [`Validator.psm1:128`](https://github.com/microsoft/winappCli/blob/18514753bb57ecbe4ca7868d9aa389540ec5f4c1/.github/issue-validator/lib/Validator.psm1#L128) <!-- finding F5 -->
  - [ ] 👍 useful <!-- wr-rate 5 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 5 down -->
  - [ ] 😕 unsure <!-- wr-rate 5 unsure -->
- Removing `needs-author-response` leaves `stale` behind: the stale job only looks at issues with `needs-author-response`, so an issue marked `stale` before the author replied keeps `stale` forever. Remove both labels together, as `label-needs-author.js` already does for PRs. [`Validator.psm1:234`](https://github.com/microsoft/winappCli/blob/18514753bb57ecbe4ca7868d9aa389540ec5f4c1/.github/issue-validator/lib/Validator.psm1#L234) <sub>Found by 1 of 2 review runs.</sub> <!-- finding F6 -->
  - [ ] 👍 useful <!-- wr-rate 6 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 6 down -->
  - [ ] 😕 unsure <!-- wr-rate 6 unsure -->
- The `probe` action checks 12 hard-coded models (up to 30 credits each). Nothing reads the result, and the list can drift from `config.json`. Probe only `lead_model` and `cross_model`, or drop the job. [`issue-validator.yml:179`](https://github.com/microsoft/winappCli/blob/18514753bb57ecbe4ca7868d9aa389540ec5f4c1/.github/workflows/issue-validator.yml#L179) <sub>Found by 1 of 2 review runs.</sub> <!-- finding F7 -->
  - [ ] 👍 useful <!-- wr-rate 7 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 7 down -->
  - [ ] 😕 unsure <!-- wr-rate 7 unsure -->
- The comment says "(your version)" when the reporter named no version: `fetch.ps1` falls back to the latest release, but the template always says "(your version)" and the image says "(reported version)". Fill in "(latest release)" when `facts.release.why` says it fell back. [`prompt.md:75`](https://github.com/microsoft/winappCli/blob/18514753bb57ecbe4ca7868d9aa389540ec5f4c1/.github/issue-validator/prompt.md#L75) <sub>Found by 1 of 2 review runs.</sub> <!-- finding F8 -->
  - [ ] 👍 useful <!-- wr-rate 8 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 8 down -->
  - [ ] 😕 unsure <!-- wr-rate 8 unsure -->
- Question: should the bot add `needs-author-response` at all? That label starts the stale auto-close, and the handoff job, `-Handoff`, `Test-BotAddedNeedsAuthor` and `Get-HandoffChanges` exist to undo it. `auto-triage: needs info` already says "waiting on the author"; let a maintainer add it when they want the stale clock. [`Validator.psm1:232`](https://github.com/microsoft/winappCli/blob/18514753bb57ecbe4ca7868d9aa389540ec5f4c1/.github/issue-validator/lib/Validator.psm1#L232) <sub>Found by 1 of 2 review runs.</sub> <!-- finding F9 -->
  - [ ] 👍 useful <!-- wr-rate 9 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 9 down -->
  - [ ] 😕 unsure <!-- wr-rate 9 unsure -->
- If `fetch` fails on an author reply, nobody gets the issue back: `post` needs a successful `fetch`, so the handoff to `needs-maintainer-response` never runs. Follow-up: run the existing handoff when `fetch` fails for an author-update. [`issue-validator.yml:432`](https://github.com/microsoft/winappCli/blob/18514753bb57ecbe4ca7868d9aa389540ec5f4c1/.github/workflows/issue-validator.yml#L432) <sub>Found by 1 of 2 review runs.</sub> <!-- finding F10 -->
  - [ ] 👍 useful <!-- wr-rate 10 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 10 down -->
  - [ ] 😕 unsure <!-- wr-rate 10 unsure -->
</details>

#### What changed in the code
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
⏸️ Not run: nothing a winapp user runs or sees changes. This PR adds a GitHub workflow and its scripts, and both builds behave the same. The checks below cover what could be run on this machine.

#### Tested live (things CI doesn't check)
| | Portable exe | MSIX install |
|---|---|---|
| `winapp --version` runs on `main` and on this PR (no product change) | ✅ | ✅ |
| A re-run after the author's reply edits only the bot's comment (PR's `publish.ps1`, 3 comments on the issue) | ❌ | – |
| The PR's comment sanitizer keeps inline code like `Task<int>` intact | ❌ | – |
| The PR's comment sanitizer removes or defangs links to outside sites | ❌ | – |
| The validator workflow end to end (needs GitHub events and tokens) | – | – |
