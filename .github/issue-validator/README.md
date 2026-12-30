# Issue validator

A maintainer adds the **`auto-validate`** label to a bug report. A few minutes later `github-actions[bot]` posts **one
comment** saying what it found and who acts next, and sets labels. On a throwaway Windows runner it:

1. reads the issue (and the issues and PRs it references);
2. installs the **winapp release the reporter used** (the first version the issue names that is a published release,
   otherwise the latest) and the **latest `main` CI build**;
3. runs the issue's own reproduction steps on both, as separate standard Windows users, and captures terminal stills
   and screenshots;
4. finds the likely code in `main` (`file:line` links) and outlines a fix;
5. asks a second model family to check the verdict and code location;
6. posts the comment and sets the labels.

```
### 🤖 Issue check · ✅ Confirmed bug
**Next →** Maintainers: ready for a fix PR. @author nothing needed, thanks for the clear report.
<sub>Tested winapp 0.9.0 (your version) and main abc1234 · suggested priority P1 · size S · AI-generated, maintainers decide</sub>
2–4 plain sentences · an annotated image · | check | 0.9.0 | main |
▸ What we ran   ▸ Where it is in the code · fix outline   ▸ Triage notes
```

## Labels

| Label | Meaning |
|---|---|
| `auto-validate` | A maintainer asked for a check. The bot never removes it. |
| `auto-triage: confirmed` | Reproduced on the latest `main` build. Never set from reading code alone. |
| `auto-triage: fixed on main` | Reproduced on the reporter's version, not on `main`; the comment links the fix and says whether a release has it. |
| `auto-triage: needs info` | The bot needs something only the author has; the comment lists exactly what. Also adds `needs-author-response`. |
| `auto-triage: can't repro` | The steps behaved as expected here, or the runner can't provide the reporter's setup. |
| `auto-triage: not a bug` | By design, a feature request, or a docs issue. |

Exactly one `auto-triage:` label at a time. It also adds a type label (`bug`, `enhancement` or `documentation`, only if the
issue has none), up to three area labels (`cli`, `ui-automation`, `devtools`, `manifest-editor`, `vs-code-extension`,
`winui-skills`, `dotnet`, `electron`, `samples`, `gui`), and `duplicate` when it finds the same report. It never
removes type or area labels, and never closes, assigns or edits an issue.

## Re-runs

While an issue is `auto-triage: needs info`, the **author's** reply (a new comment, or an edit to the issue body) runs it
again. A reply posted while a check is running counts too: it waits for that check to finish. The same comment is
updated with a line saying what the new information changed, and the verdict label is swapped. If the new verdict isn't `needs info`, the `needs-author-response` the bot added is removed. Each issue gets
at most 5 runs; after that a maintainer can run it by hand (Actions → *Issue validator* → Run workflow,
`action=validate`, `reason=manual`).
If the author replies but no new verdict comes (the re-run fails, or the issue is at 5 runs), the bot swaps the
`needs-author-response` it added for `needs-maintainer-response` and leaves the comment as it is, so the stale
workflow doesn't close an issue whose author answered.

## Files

| File | What |
|---|---|
| `router.ps1` | Decides whether an event starts a run, from the issue's current state |
| `fetch.ps1` | Reads the issue, references and labels; downloads both builds (release checked against GitHub's SHA-256 digest) |
| `prompt.md`, `build-prompt.ps1` | The agent's instructions |
| `lib/Validator.psm1` | The comment sanitizer, the state footer, and the routing and label rules (tested in `scripts/tests/IssueValidator.Tests.ps1`) |
| `publish.ps1` | Sanitizes the comment, uploads images to the `issue-validator-media` branch, posts or edits the one comment, sets labels; `-DryRun` only prints what it would do |
| `setup-labels.ps1` | Creates or updates the six labels (Actions → *Issue validator* → `action=setup-labels`) |
| `config.json` | Labels, area list, models, caps |

The runner side users, isolation check, the agent's tool server (no shell), evidence images and log encryption are the AI
reviewer's, used from `.github/ai-review` (one copy for both).

winapp telemetry is off for every run (`WINAPP_CLI_TELEMETRY_OPTOUT=1`, set machine-wide and checked before any winapp
runs). How the token is kept away from the issue's steps: [SECURITY.md](SECURITY.md).

**To turn it off:** Actions → *Issue validator* → *Disable workflow*.
