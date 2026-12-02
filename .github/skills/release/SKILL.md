---
name: release
description: Plan, track, and ship a WinApp release in microsoft/winappcli. Activate for "start a release", "cut a release", "create the release issue", "release checklist", "draft release notes", "draft the release blog post", "check release status", or "what's left for the release". Creates the release checklist issue, drafts release notes and blog posts, runs start-release.ps1 only with explicit confirmation, and validates published channels. Never merges PRs or publishes blog posts.
infer: true
---

# Release

Use this for releasing this repository, not as a shipped WinApp plugin skill.
[`.github/RELEASING.md`](../../RELEASING.md) is the canonical runbook: read it before
acting and don't restate it to the user. This skill adds how an agent drives it.

## Authority

- Creating or updating the checklist issue, drafting notes or a blog post, and reading
  pipeline or release state are allowed when the user asks for them.
- **Ask first** before anything that ships or is visible outside the repo:
  `start-release.ps1` without `-DryRun`, editing or promoting the GitHub release,
  re-queuing the pipeline, or posting announcements.
- **Never** merge the bump PR, merge WinGet, MS Learn, or plugin catalog PRs,
  publish a blog post, or delete `rel/v*` branches. Hand those to a human.

## 1. Create the release checklist issue

Every release has exactly one checklist issue, titled `Release v<VERSION>`.

1. Get the version: `version.json` on `origin/main`, unless the user names one.
   `NEXT_VERSION` is that version with the patch number plus one.
2. Check for an existing issue first and reuse it if found:

   ```powershell
   gh issue list --repo microsoft/winappCli --state all --search "Release v<VERSION> in:title" --json number,title,state,url
   ```

3. Ask the user (one `ask_user` form) for anything missing: release owner GitHub login,
   target date, and release type (`Major`, `Minor`, or `Patch`). Major and minor
   releases keep the **(major/minor)** items: bug bash and blog post.
4. Fill [`references/release-checklist.md`](references/release-checklist.md): replace
   `{{VERSION}}`, `{{NEXT_VERSION}}`, `{{OWNER}}`, `{{TARGET_DATE}}`, `{{RELEASE_TYPE}}`.
   For patch releases, strike through (`~~...~~`) the text of **(major/minor)** items.
   Write the result to a temp file, create the issue, then delete the file:

   ```powershell
   gh issue create --repo microsoft/winappCli --title "Release v<VERSION>" --body-file <file> --assignee <OWNER>
   ```

5. Reply with the issue link.

To update progress, check items by editing the body (`gh issue edit <n> --body-file`)
after re-reading the current body, so manual edits by others aren't lost.

## 2. Draft release notes

The pipeline's AI summary no longer works and falls back to raw GitHub notes, so
curated notes are written before the release.

1. Get the raw list of changes since the last release:

   ```powershell
   $env:GH_TOKEN = gh auth token   # needed for the GitHub API; takes about 2 minutes
   .\scripts\generate-release-notes.ps1 -SkipAI -OutputPath "$env:TEMP\winapp-notes-raw.md"
   ```

2. Read the merged PRs it lists (`gh pr view <n>`) for anything unclear.
3. Write notes for users, following the plain-language rules in `AGENTS.md`:
   - **Highlights:** 2 to 5 user-visible changes, each with one example command.
   - **Breaking changes:** what breaks and what to do instead. Omit the section if none.
   - **New and improved, Fixes:** one line each, with the PR link.
   - Leave out internal-only changes (CI, refactors, test-only, dependency bumps
     without user impact).
4. Post the draft as a comment on the release issue and check its checklist item.
   Delete temp files.

## 3. Draft the blog post (major and minor releases)

Base it on the reviewed release notes. Structure: a one-paragraph summary of what's
new and why it matters, a section per highlight with a short runnable example, breaking
changes and upgrade steps, and how to install or update (`winget`, `npm`, NuGet). Keep
it in plain language with no marketing filler. Post it as a comment on the release
issue for team and PMM review. Publishing and scheduling are done by a human.

## 4. Cut the release

1. Confirm the checklist's sections 1 and 2 are done, or that the user accepts the gaps.
2. Make sure the local clone is on `main`, clean, and up to date (`git pull --ff-only`).
   In a worktree session, run this from the main checkout only if the user asks.
3. Run `.\scripts\start-release.ps1 -DryRun` and show the user the plan.
4. Only after the user confirms, run `.\scripts\start-release.ps1` (add `-Version`
   if they chose a different version). It prompts y/N; don't pass `-SkipConfirmation`.
5. Add the pipeline run and bump PR links to the issue table and check the items.

If the script fails, follow the cleanup it prints and the Recovery section of the runbook.

## 5. Check status and validate

Report what's done and what's blocked, item by item, using:

```powershell
gh release view v<VERSION> --repo microsoft/winappCli --json isPrerelease,assets,url
npm view @microsoft/winappcli@<VERSION> version
gh pr list --repo microsoft/winget-pkgs --search "Microsoft.WinAppCli <VERSION>" --state all
winget show Microsoft.WinAppCli
gh run list --repo microsoft/winappCli --workflow update-plugin-catalogs.yml --limit 3
gh pr list --repo microsoft/win-dev-skills --search "v<VERSION>" --state all
gh pr list --repo github/awesome-copilot --search "winappcli v<VERSION>" --state all
```

The plugin catalog PRs open only after the GitHub release is marked latest. If the
workflow failed, suggest the manual re-run from the runbook's After the release section.
For NuGet, check the package pages on nuget.org. For the pipeline, use the run link on
the issue. When a channel failed, suggest the re-run options from the runbook's Pipeline
section and ask before queuing anything.
