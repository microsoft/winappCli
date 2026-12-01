Release checklist for winapp **v{{VERSION}}**. Runbook: [`.github/RELEASING.md`](https://github.com/microsoft/winappCli/blob/main/.github/RELEASING.md).

| | |
|---|---|
| Release owner | @{{OWNER}} |
| Target date | {{TARGET_DATE}} |
| Release type | {{RELEASE_TYPE}} |
| Pipeline run | _link when started_ |
| Bump PR | _link when opened_ |
| GitHub release | https://github.com/microsoft/winappCli/releases/tag/v{{VERSION}} |

Items marked **(major)** apply only to releases with major new features. Strike them through otherwise.

## 1. Plan and readiness

- [ ] Release owner and target date set (above)
- [ ] All planned features complete and merged
- [ ] CI on `main` green (`build-and-package`)
- [ ] Latest weekly release rehearsal green ([pipeline](https://dev.azure.com/microsoft/pde-oss/_build?definitionId=182109))
- [ ] **(major)** Bug bash scheduled, with time left to fix findings
- [ ] **(major)** Bug bash held; findings filed and release blockers fixed
- [ ] Docs, guides, samples, plugin skills, and `README.md` up to date

## 2. Communications prep

- [ ] Release notes drafted and posted as a comment on this issue
- [ ] Release notes reviewed by the team
- [ ] **(major)** Blog post drafted (link: )
- [ ] **(major)** Blog post reviewed (team, PMM, CELA/PR if needed)
- [ ] **(major)** Blog post finalized and scheduled for the release date

## 3. Cut the release

- [ ] `.\scripts\start-release.ps1 -DryRun` looks correct
- [ ] `.\scripts\start-release.ps1` run; `rel/v{{VERSION}}` pushed
- [ ] Release pipeline run linked above and `Build` stage green
- [ ] ESRP approvals granted for npm and NuGet
- [ ] Bump PR (`bump/v{{NEXT_VERSION}}`) reviewed and merged

## 4. Publish and validate

- [ ] GitHub release `v{{VERSION}}` exists with all assets (zips, MSIX, npm tarball, NuGet packages)
- [ ] Curated release notes replace the generated notes on the GitHub release
- [ ] GitHub release changed from prerelease to latest
- [ ] npm: `npm view @microsoft/winappcli@{{VERSION}} version` resolves
- [ ] NuGet: packages at `{{VERSION}}` listed on nuget.org
- [ ] Symbols published
- [ ] WinGet PR in `microsoft/winget-pkgs` merged; `winget show Microsoft.WinAppCli` shows `{{VERSION}}`
- [ ] MS Learn PR in `MicrosoftDocs/windows-dev-docs-pr` merged
- [ ] Installed from each channel and ran `winapp --version` plus a quick smoke test

## 5. Announce

- [ ] **(major)** Blog post published (link: )
- [ ] Shared on social channels (X, LinkedIn, Discord, GitHub Discussions)
- [ ] Internal email sent with highlights and links to the release notes, blog post, and docs
- [ ] **(major)** PMM social amplification coordinated

## 6. Monitor

- [ ] New issues and feedback triaged for one week after release
- [ ] Any critical issue patched or rolled back
- [ ] This issue closed
