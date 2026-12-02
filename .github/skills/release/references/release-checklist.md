Release checklist for WinApp **v{{VERSION}}**. Runbook: [`.github/RELEASING.md`](https://github.com/microsoft/winappCli/blob/main/.github/RELEASING.md).

| | |
|---|---|
| Release owner | @{{OWNER}} |
| Target date | {{TARGET_DATE}} |
| Release type | {{RELEASE_TYPE}} |
| Pipeline run | _link when started_ |
| Bump PR | _link when opened_ |
| GitHub release | https://github.com/microsoft/winappCli/releases/tag/v{{VERSION}} |

Items marked **(major/minor)** are skipped for patch releases. Strike them through for a patch.

## 1. Plan and readiness

- [ ] Release owner and target date set (above)
- [ ] All planned features complete and merged
- [ ] CI on `main` green (`build-and-package`)
- [ ] Latest weekly release rehearsal green ([pipeline](https://dev.azure.com/microsoft/pde-oss/_build?definitionId=182109))
- [ ] **(major/minor)** Bug bash scheduled, with time left to fix findings
- [ ] **(major/minor)** Bug bash held; findings filed and release blockers fixed
- [ ] Docs, guides, samples, and `README.md` up to date
- [ ] WinApp and WinUI plugin skills (`plugins/winapp/`, `plugins/winui/`) cover new or changed commands

## 2. Communications prep

- [ ] Release notes drafted and posted as a comment on this issue
- [ ] Release notes reviewed by the team
- [ ] **(major/minor)** Headline features for the blog post chosen
- [ ] **(major/minor)** Blog post draft PR opened in wpd-devrel (link: )
- [ ] **(major/minor)** Demo videos or GIFs and screenshots captured for each headline feature, all with rounded corners
- [ ] **(major/minor)** Header image created from the release skill's template
- [ ] **(major/minor)** Blog post reviewed on the draft PR (team, product marketing, legal and PR review if needed)
- [ ] **(major/minor)** Blog post finalized and scheduled for the release date

## 3. Cut the release

- [ ] `.\scripts\start-release.ps1 -DryRun` looks correct
- [ ] `.\scripts\start-release.ps1` run; `rel/v{{VERSION}}` pushed
- [ ] Release pipeline run linked above and all stages green
- [ ] Bump PR (`bump/v{{NEXT_VERSION}}`) reviewed and merged

## 4. Publish and validate

- [ ] GitHub release `v{{VERSION}}` exists with all assets (zips, MSIX, npm tarball, NuGet packages)
- [ ] Curated release notes replace the generated notes on the GitHub release
- [ ] GitHub release changed from prerelease to latest (this starts the plugin catalog PRs below)
- [ ] npm: `npm view @microsoft/winappcli@{{VERSION}} version` resolves
- [ ] NuGet: packages at `{{VERSION}}` listed on nuget.org
- [ ] Symbols published
- [ ] WinGet PR in `microsoft/winget-pkgs` merged; `winget show Microsoft.WinAppCli` shows `{{VERSION}}`
- [ ] MS Learn PR in `MicrosoftDocs/windows-dev-docs-pr` merged
- [ ] `Update plugin catalogs` workflow succeeded
- [ ] Plugin catalog PR in `microsoft/win-dev-skills` merged (pins the `winappcli` and `winui` plugins to `v{{VERSION}}`)
- [ ] Plugin catalog PR in `github/awesome-copilot` merged
- [ ] Installed from each channel and ran `winapp --version` plus a quick smoke test

## 5. Announce

- [ ] **(major/minor)** Blog post published (link: )
- [ ] Shared on social channels (X, LinkedIn, Discord, GitHub Discussions)
- [ ] This issue closed
