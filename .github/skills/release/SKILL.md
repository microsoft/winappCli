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
- **Never** merge the bump PR, merge WinGet, MS Learn, plugin catalog, or blog PRs,
  publish a blog post, or delete `rel/v*` branches. Hand those to a human.

## 1. Create the release checklist issue

Every release has exactly one checklist issue, titled `Release v<VERSION>`.

1. Ask the user (one `ask_user` form) for anything missing: release owner GitHub login,
   target date, and release type (`Major`, `Minor`, or `Patch`). Major and minor
   releases keep the **(major/minor)** items: bug bash and blog post.
2. Work out the version from the release type. `version.json` on `origin/main` only
   ever holds the next **patch** version (the bump PR adds one to the patch number), so
   it is right for patch releases only. Start from the last released version, the
   highest `rel/v*` branch (compare numerically, so `0.10.0` is higher than `0.9.0`):

   ```powershell
   git ls-remote --heads origin "rel/v*"
   git show origin/main:version.json
   ```

   | Release type | Last release `0.8.0` gives |
   |---|---|
   | Patch | `0.8.1` (patch plus one; normally matches `version.json`) |
   | Minor | `0.9.0` (minor plus one, patch reset to 0) |
   | Major | `1.0.0` (major plus one, minor and patch reset to 0) |

   If the user named a version, use it instead.
3. **Confirm the version with the user before doing anything else.** Ask in a separate
   `ask_user` form, with the computed version as the default, and show the last release,
   the release type, and the `version.json` value. If the confirmed version differs from
   `version.json`, say that the release will be cut with `-Version <VERSION>`. Don't
   create the issue until the user confirms. `NEXT_VERSION` is the confirmed version
   with the patch number plus one (`0.9.0` gives `0.9.1`).
4. Check for an existing issue first and reuse it if found:

   ```powershell
   gh issue list --repo microsoft/winappCli --state all --search "Release v<VERSION> in:title" --json number,title,state,url
   ```

5. Fill [`references/release-checklist.md`](references/release-checklist.md): replace
   `{{VERSION}}`, `{{NEXT_VERSION}}`, `{{OWNER}}`, `{{TARGET_DATE}}`, `{{RELEASE_TYPE}}`.
   For patch releases, strike through (`~~...~~`) the text of **(major/minor)** items.
   Write the result to a temp file, create the issue, then delete the file:

   ```powershell
   gh issue create --repo microsoft/winappCli --title "Release v<VERSION>" --body-file <file> --assignee <OWNER>
   ```

6. Reply with the issue link.

To update progress, check items by editing the body (`gh issue edit <n> --body-file`)
after re-reading the current body, so manual edits by others aren't lost.

## 2. Draft release notes

The pipeline's AI summary no longer works and falls back to raw GitHub notes, so
curated notes are written before the release.

1. Get the raw list of changes since the last release:

   ```powershell
   git fetch origin   # summarize main, not whatever branch is checked out
   $env:GH_TOKEN = gh auth token   # needed for the GitHub API; takes about 2 minutes
   .\scripts\generate-release-notes.ps1 -SkipAI -CurrentRef (git rev-parse origin/main) -CurrentTag v<VERSION> -OutputPath "$env:TEMP\winapp-notes-raw.md"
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

The blog post is written and reviewed as a **draft PR in this repo**, so reviewers can
comment line by line. The PR holds the post twice: `post.md` for review and `post.html`
to paste into the blog editor's text (HTML) view. Past posts to match:
[#ifdef Windows](https://devblogs.microsoft.com/ifdef-windows/), especially
[WinApp CLI v0.8](https://devblogs.microsoft.com/ifdef-windows/windows-app-development-cli-v0-8/),
[v0.7.0](https://devblogs.microsoft.com/ifdef-windows/winappcli-v0-7-0-release-announcement/), and
[v0.6](https://devblogs.microsoft.com/ifdef-windows/windows-app-development-cli-v0-6-create-new-winui-applications-sign-packages-with-azure-and-more/).

### Ask what to highlight

Before writing, ask the developer (one `ask_user` form), proposing answers from the
reviewed release notes:

- The 3 to 6 headline features, and which one leads (it becomes the title).
- Who the author is: name and job title, as they write it.
- Which features get a demo video or GIF, and who records them.
- Anything to leave out, such as experimental features not ready to promote.

### Open the draft PR

1. Create a branch `blog/v<VERSION>` from `main`. Put the post in
   `blog/v<VERSION>/post.md` and `blog/v<VERSION>/post.html`, and its images in
   `blog/v<VERSION>/images/`. Don't put it under `docs\`: every Markdown file there is
   published to MS Learn.
2. Write the post (guidance below) in `post.md`, then produce `post.html` from it
   (see [Blog editor HTML](#blog-editor-html)). Capture the images and demo videos, and
   create the header image. Capture with the `winapp ui` commands against the running app:

   ```powershell
   winapp ui screenshot -a <app> -o blog/v<VERSION>/images/<feature>.png
   winapp ui record -a <app> --cursor --duration-sec 10 -o blog/v<VERSION>/images/<feature>.mp4
   ```
3. Open a draft PR titled `Blog: WinApp CLI v<VERSION>` and ask before pushing. The PR
   is for review only: close it without merging once the post is published.
4. Link the PR from the release issue and check the blog draft item.

For consistent visuals and video, the team's
[gim-home/wpd-devrel](https://github.com/gim-home/wpd-devrel) tool (needs a Microsoft
GitHub account) has a `winapp-blog-post` skill with the house voice. Use it when `gh`
can reach that repo.

### What every release post needs

- **Structure:** header image, an intro with a highlights list, how to install, one
  section per headline feature, other notable changes, bug fixes, breaking changes (with
  what to change), and "Get started today" with install commands. Release posts run 600
  to 1,400 words.
- **Each feature:** the problem, the command, what the reader sees, limits or preview
  status, and one link to the guide. Check every command and flag with
  `winapp <command> --help` on the released version.
- **Demo videos and images for key features:** each headline feature gets a short GIF or
  video of the real app, or a real screenshot, with alt text that says what happens.
- **Rounded corners on every image,** including the header, screenshots, and GIFs. Round
  PNG screenshots with a transparent 16 px corner radius, for example:

  ```powershell
  python -c "import sys;from PIL import Image,ImageDraw;i=Image.open(sys.argv[1]).convert('RGBA');m=Image.new('L',i.size,0);ImageDraw.Draw(m).rounded_rectangle((0,0,*i.size),radius=16,fill=255);i.putalpha(m);i.save(sys.argv[1])" <image.png>
  ```

- **Voice:** plain, present tense, "we" for the team and "you" for the reader. No hype
  words or "Let's dive in!". Say "public preview" once. Start each section heading with
  one emoji, as the template does.

### Blog editor HTML

[`assets/blog-template.html`](assets/blog-template.html) is the v0.7.0 post as it was
pasted into the blog editor. Use it **only as a formatting reference**. Never copy its
wording, features, commands, links, or image URLs: every sentence in `post.html` comes
from this release's `post.md`, and its features are the ones the developer chose above.

Match the template's markup:

- No `<html>`, `<head>`, or `<body>`, and no `<h1>`: the editor supplies the title.
  Open with the header image, then the intro paragraph and a `<ul>` of highlights.
- Plain paragraphs are bare text separated by blank lines, not `<p>` tags.
- After the highlights, the install line, `&nbsp;`, and the
  `[cta-button text="..." url="https://github.com/microsoft/winappCli" color="btn-primary" align="left"]`
  shortcode, then "Here's a tour of what's new."
- Each feature is an `<h2>` (with `<h3>` for subsections), followed by its paragraphs
  inside `<div>`, with a blank line after `<div>` and before `</div>`.
- Inline code: `<code class="language-default">`. Code blocks:
  `<pre class="prettyprint language-default"><code class="language-default">...</code></pre>`,
  with `<`, `>`, and `&` escaped inside.
- Lists: `<ul>` with `<li><strong>Name</strong>: description</li>`.
- Images: `<a href="images/<name>.png"><img class="aligncenter" src="images/<name>.png" alt="<what happens>" width="<w>" height="<h>" /></a>`.
  Keep the relative `images/` paths; the author replaces them after uploading. Videos
  hosted on YouTube use `[embed]<url>[/embed]`. Mark a missing capture with
  `<!-- Screenshot placeholder: <what to capture> -->`.
- End with the "Get started today" section: a recap, `<strong>Install via WinGet:</strong>`
  and `<strong>Install via npm:</strong>` code blocks, and "Happy building!".

Keep `post.md` and `post.html` in sync: when review changes `post.md`, regenerate
`post.html` in the same commit.

### Header image

The header follows the v0.8 hero: the pixel "> winapp cli" wordmark, a version pill,
and a list of headline features on a dark card with rounded corners. Fill in
[`assets/blog-header.html`](assets/blog-header.html) with URL parameters (`|` separates
features; keep it to about 7 short labels) and screenshot it with headless Edge:

```powershell
$html = (Resolve-Path .github\skills\release\assets\blog-header.html).Path -replace '\\', '/'
$q = 'version=v<VERSION>&features=' + [uri]::EscapeDataString('First feature|Second feature') -replace '%7C', '|'
& "${env:ProgramFiles(x86)}\Microsoft\Edge\Application\msedge.exe" --headless=new --disable-gpu `
  --hide-scrollbars --default-background-color=00000000 --force-device-scale-factor=2 `
  --window-size=950,514 --screenshot="$PWD\cover.png" "file:///${html}?$q"
```

This writes a 1900x1028 PNG with transparent corners. View it to check that the
features fit on three lines or fewer, then save it as
`blog/v<VERSION>/images/header.png`.

Publishing and scheduling the post are done by a human after the PR is approved.

## 4. Cut the release

1. Confirm the checklist's sections 1 and 2 are done, or that the user accepts the gaps.
2. Make sure the local clone is on `main`, clean, and up to date (`git pull --ff-only`).
   Then confirm `git rev-list origin/main..HEAD` prints nothing; if it lists commits,
   stop and ask, because the release would include them unreviewed.
   In a worktree session, run this from the main checkout only if the user asks.
3. Confirm the version again with the user: show the version from the release issue
   title next to the current `version.json` on `origin/main`. Use the issue's version.
4. Run `.\scripts\start-release.ps1 -DryRun` and show the user the plan. If the version
   differs from `version.json` (always the case for major and minor releases), pass
   `-Version <VERSION>` here too, so the preview matches the real run. Check that the
   plan shows `rel/v<VERSION>` and `bump/v<NEXT_VERSION>`.
5. Only after the user confirms, run `.\scripts\start-release.ps1` with the same
   arguments minus `-DryRun`. It prompts y/N; don't pass `-SkipConfirmation`.
6. Add the pipeline run and bump PR links to the issue table and check the items.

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
the issue. When a channel failed, suggest **Rerun failed stages** on that run (see the
runbook's After the release section) and ask before re-running anything.
