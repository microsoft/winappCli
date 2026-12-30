<!-- winapp-reviewer v1 -->
### 🤖 AI review · ✅ No blocking findings
**Next →** A maintainer can approve.

<sub>Reviewed `e13ecfe` · re-checked the changes since `adec495` · AI-generated, maintainers decide</sub>

This PR makes `winapp restore` stop with the file name and line number when it can't read `winapp.yaml`, instead of quietly restoring the default SDK packages. The last blocking case is fixed: a file with unresolved merge-conflict markers now fails with exit code 1, and the PR build was tested live on `e13ecfe` (portable exe). Five minor gaps remain. Each needs an unusual `winapp.yaml` layout.

<details><summary>Since the last review (<code>adec495</code> → <code>e13ecfe</code>)</summary>

The new commit changes how the check reads top-level lines. A line must now look like a YAML `key:` line, a list item under a key, a `---`/`...` marker, a `%` directive, or the closing `]`/`}` of a multi-line value. Merge-conflict markers, JSON and other non-YAML text now fail with `expected a 'key:' line`. The rest of the diff is a merge of `main`.

| Earlier finding | Status |
|---|---|
| Merge-conflict markers still pass, and restore exits 0 | ✅ fixed: fails on the marker's line with exit code 1, checked live ([`ConfigService.cs:303`](https://github.com/microsoft/winappCli/blob/e13ecfe522c53ff356ba21d95c3719e319cc9f8c/src/winapp-CLI/WinApp.Cli/Services/ConfigService.cs#L303-L322)). See the image below. |
| No space after the colon (`version:2.7.2`) is rejected | still open: package-entry parsing is unchanged ([`ConfigService.cs:339`](https://github.com/microsoft/winappCli/blob/e13ecfe522c53ff356ba21d95c3719e319cc9f8c/src/winapp-CLI/WinApp.Cli/Services/ConfigService.cs#L339)) |
| A list nested inside a package entry fails restore | still open: unchanged ([`ConfigService.cs:232`](https://github.com/microsoft/winappCli/blob/e13ecfe522c53ff356ba21d95c3719e319cc9f8c/src/winapp-CLI/WinApp.Cli/Services/ConfigService.cs#L232)) |
| A top-level value containing `packages:` fails with line 1 | ✅ fixed: the scan for `packages` inside a line's value was removed. The PR now restores all 7 pins live. |
| The "Indent each package" hint is added to every error | still open: unchanged, and now it also follows the conflict-marker error ([`WorkspaceSetupService.cs:107`](https://github.com/microsoft/winappCli/blob/e13ecfe522c53ff356ba21d95c3719e319cc9f8c/src/winapp-CLI/WinApp.Cli/Services/WorkspaceSetupService.cs#L107)) |

![PR build: a winapp.yaml with merge-conflict markers fails on line 2 with exit code 1 and creates no .winapp folder](https://github.com/microsoft/winappCli/blob/a839350103ac1bc07126dd86d3ec938eba60b052/pr-1544/e13ecfe-52853245786/r1-finding-1.png?raw=true)
</details>

#### Findings
<sub>Maintainers: tick 👍 / 👎 / 😕 under a finding to rate it. Ratings help tune the reviewer.</sub>

None blocking ✅

<details><summary>⚪ 5 minor findings</summary>

- Some files that restore on main are now rejected when there's no space after the colon. Examples: `version:2.7.2` gets `line 3: expected 'name:' or 'version:'`, and `name:Value` gets the same error on line 2. Both errors point at a line that does contain the key. The `version:` case was checked live again on `e13ecfe`. The fix: accept the key the way `Parse` does, or say "add a space after ':'". [`ConfigService.cs:339`](https://github.com/microsoft/winappCli/blob/e13ecfe522c53ff356ba21d95c3719e319cc9f8c/src/winapp-CLI/WinApp.Cli/Services/ConfigService.cs#L339) <!-- finding F2 -->
  - [ ] 👍 useful <!-- wr-rate 2 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 2 down -->
  - [ ] 😕 unsure <!-- wr-rate 2 unsure -->
- A list nested inside a package entry (`tags:` / `- x`) is read as a new entry and fails with `line 5: expected 'name:' or 'version:'`, though `Parse` reads the package fine. The fix: only treat `- ` as a new entry at the entries' own indentation. [`ConfigService.cs:232`](https://github.com/microsoft/winappCli/blob/e13ecfe522c53ff356ba21d95c3719e319cc9f8c/src/winapp-CLI/WinApp.Cli/Services/ConfigService.cs#L232) <!-- finding F3 -->
  - [ ] 👍 useful <!-- wr-rate 3 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 3 down -->
  - [ ] 😕 unsure <!-- wr-rate 3 unsure -->
- The fixed hint "Indent each package under 'packages:'…" is added to every error, including ones it doesn't fit. Examples: a misspelled key, a repeated `version`, and now merge-conflict markers (`line 2: expected a 'key:' line. Indent each package under 'packages:' …`). The fix: drop the hint, or use a neutral wording. [`WorkspaceSetupService.cs:107`](https://github.com/microsoft/winappCli/blob/e13ecfe522c53ff356ba21d95c3719e319cc9f8c/src/winapp-CLI/WinApp.Cli/Services/WorkspaceSetupService.cs#L107) <!-- finding F5 -->
  - [ ] 👍 useful <!-- wr-rate 5 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 5 down -->
  - [ ] 😕 unsure <!-- wr-rate 5 unsure -->
- YAML's explicit-key form at the top level is now rejected. Example: `? description` / `: Build settings` above a valid `packages:` list fails with `line 1: expected a 'key:' line` and exit code 1 (checked live). Before this check, restore skipped those lines and read the pins. Hand-written files almost never use this form. The fix: in `IsTopLevelYamlLine`, accept a line that starts with `? ` or `: `. [`ConfigService.cs:320`](https://github.com/microsoft/winappCli/blob/e13ecfe522c53ff356ba21d95c3719e319cc9f8c/src/winapp-CLI/WinApp.Cli/Services/ConfigService.cs#L320) <!-- finding F6 --> <sub>New since `adec495`.</sub>
  - [ ] 👍 useful <!-- wr-rate 6 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 6 down -->
  - [ ] 😕 unsure <!-- wr-rate 6 unsure -->
- A `%YAML 1.2` line counts as a top-level key, so the guard against a file that starts with a list no longer applies. Example: `%YAML 1.2` followed by `- name: …` / `  version: …` (no `packages:`) prints `lists no packages. Nothing to restore.` and exits 0 (checked live). Without the directive, the same list fails on line 1. The fix: `continue` after a `%` line without setting `sawTopLevelKey`, the same way the code handles `---`. [`ConfigService.cs:316`](https://github.com/microsoft/winappCli/blob/e13ecfe522c53ff356ba21d95c3719e319cc9f8c/src/winapp-CLI/WinApp.Cli/Services/ConfigService.cs#L316) <!-- finding F7 --> <sub>New since `adec495`.</sub>
  - [ ] 👍 useful <!-- wr-rate 7 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 7 down -->
  - [ ] 😕 unsure <!-- wr-rate 7 unsure -->
</details>

#### What changed, for the user
<sub>From the review of `adec495` · This PR's new commit didn't change what users see for the documented repro (an invalid file still fails with its line).</sub>
![winapp restore on an invalid winapp.yaml: main restores the default packages and exits 0; the PR names the file and line and exits 1](https://github.com/microsoft/winappCli/blob/23fb5480b7913dd29b5e3f6e73157bfe6c11e343/pr-1544/adec495-52411900550/r1-whatchanged.png?raw=true)

<details><summary>Plain before / after screenshots</summary>

**Before · main**

![main: "Nothing to restore", then the default packages are restored, exit 0](https://github.com/microsoft/winappCli/blob/23fb5480b7913dd29b5e3f6e73157bfe6c11e343/pr-1544/adec495-52411900550/r1-before-term.png?raw=true)

**After · this PR**

![PR: "Can't read ... line 1", exit 1, no .winapp folder](https://github.com/microsoft/winappCli/blob/23fb5480b7913dd29b5e3f6e73157bfe6c11e343/pr-1544/adec495-52411900550/r1-after-term.png?raw=true)
</details>

#### What changed in the code
<sub>From the review of `adec495` · Same components and flow; only the line check inside ConfigService.FindFormatError changed.</sub>
<sub>🆕 new · ✏️ changed · 🗑️ removed · no tag = unchanged</sub>

```mermaid
flowchart LR
  subgraph BEFORE["Before · main"]
    direction TB
    b_cmd["winapp restore"] --> b_ws["WorkspaceSetupService"]
    b_ws --> b_parse["ConfigService.Parse<br/>line-by-line reader"]
    b_ws --> b_init["Config step<br/>🗑️ 'Nothing to restore' that<br/>still returned 'continue'"]:::del
    b_init --> b_defaults["Default SDK packages<br/>installed into .winapp"]
  end
  subgraph AFTER["After · this PR"]
    direction TB
    a_cmd["winapp restore"] --> a_ws["✏️ WorkspaceSetupService<br/>checks winapp.yaml first"]:::chg
    a_ws --> a_check["🆕 ConfigService.FindFormatError<br/>line-based format check"]:::new
    a_check --> a_err["🆕 Error with path + line<br/>exit 1"]:::new
    a_ws --> a_parse["ConfigService.Parse<br/>line-by-line reader"]
    a_parse --> a_none["🆕 'lists no packages'<br/>exit 0, nothing installed"]:::new
    a_parse --> a_pinned["Pinned packages<br/>installed into .winapp"]
  end
  BEFORE ~~~ AFTER
  classDef new stroke:#2da44e,stroke-width:3px
  classDef chg stroke:#d4a72c,stroke-width:3px
  classDef del stroke:#cf222e,stroke-width:2px,stroke-dasharray:6 4
```

<details><summary><b>How it flows</b> · 🆕 restore checks winapp.yaml's format first and stops with the line · ✏️ an empty package list now stops with exit 0 instead of restoring the defaults</summary>

**Before · main**

```mermaid
sequenceDiagram
  actor U as User
  participant R as winapp restore
  participant W as WorkspaceSetupService
  participant C as ConfigService
  participant N as NuGet
  U->>R: winapp restore (invalid winapp.yaml)
  R->>W: SetupWorkspaceAsync
  W->>C: Load() / Parse
  C-->>W: 0 packages
  W-->>U: "Nothing to restore" (returns 0 = continue)
  W->>N: install default SDK package versions
  W-->>U: "Restore completed successfully", exit 0
```

**After · this PR**

```mermaid
sequenceDiagram
  actor U as User
  participant R as winapp restore
  participant W as WorkspaceSetupService
  participant C as ConfigService
  participant N as NuGet
  U->>R: winapp restore
  R->>W: SetupWorkspaceAsync
  W->>C: 🆕 FindFormatError(file text)
  C-->>W: 🆕 "line N: reason" or null
  W-->>U: 🆕 "Can't read <path>, line N ..." exit 1 (if error)
  W->>C: ✏️ Load() / Parse, before any setup
  W-->>U: ✏️ "<path> lists no packages. Nothing to restore." exit 0 (if 0 packages)
  W->>N: install pinned versions (unchanged)
```
</details>

<details><summary><b>💡 Explain it simply</b></summary>

`winapp restore` reinstalls the SDK package versions pinned in `winapp.yaml`. Before this PR, if winapp couldn't read the file, it said "Nothing to restore" and then quietly installed its own default versions. That isn't what the project pinned. Now restore checks the file's format first. If a line is wrong, it stops and names the file and line. If the list is empty, it stops without installing anything. One common broken case still gets through: a file with leftover git merge-conflict markers.
</details>

#### Before → after · recorded live
<sub>AFTER only, PR build `e13ecfe`, portable exe: the merge-conflict file from the earlier blocking finding. The `main` recording is unchanged and stays below.</sub>

**After · this PR · portable exe**

[![After · this PR · portable exe: PR build e13ecfe: Get-Content of a winapp.yaml with merge-conflict markers, then winapp restore prints 'Can't read ..., line 2: expected a key: line', $LASTEXITCODE is 1, Test-Path .winapp is False. The window opens with the output already shown (the commands ran during window setup).](https://github.com/microsoft/winappCli/blob/a839350103ac1bc07126dd86d3ec938eba60b052/pr-1544/e13ecfe-52853245786/r1-after.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/a839350103ac1bc07126dd86d3ec938eba60b052/pr-1544/e13ecfe-52853245786/r1-after.mp4?raw=true)
<sub>▶ [Full recording (MP4, 14 s)](https://github.com/microsoft/winappCli/blob/a839350103ac1bc07126dd86d3ec938eba60b052/pr-1544/e13ecfe-52853245786/r1-after.mp4?raw=true)</sub>

<details><summary>Earlier: Before → after · recorded live · `adec495` (full review)</summary>

<sub>Same steps on `main` and on this PR, portable exe</sub>

**Before · main · portable exe**

[![Before · main · portable exe: Show the invalid winapp.yaml, then run winapp restore: 'Nothing to restore', then the default packages are installed, exit 0, .winapp created](https://github.com/microsoft/winappCli/blob/23fb5480b7913dd29b5e3f6e73157bfe6c11e343/pr-1544/adec495-52411900550/r1-before.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/23fb5480b7913dd29b5e3f6e73157bfe6c11e343/pr-1544/adec495-52411900550/r1-before.mp4?raw=true)
<sub>▶ [Full recording (MP4, 52 s)](https://github.com/microsoft/winappCli/blob/23fb5480b7913dd29b5e3f6e73157bfe6c11e343/pr-1544/adec495-52411900550/r1-before.mp4?raw=true)</sub>


**After · this PR · portable exe**

[![After · this PR · portable exe: Same file: winapp restore prints Can't read path, line 1, exit 1, no .winapp](https://github.com/microsoft/winappCli/blob/23fb5480b7913dd29b5e3f6e73157bfe6c11e343/pr-1544/adec495-52411900550/r1-after.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/23fb5480b7913dd29b5e3f6e73157bfe6c11e343/pr-1544/adec495-52411900550/r1-after.mp4?raw=true)
<sub>▶ [Full recording (MP4, 39 s)](https://github.com/microsoft/winappCli/blob/23fb5480b7913dd29b5e3f6e73157bfe6c11e343/pr-1544/adec495-52411900550/r1-after.mp4?raw=true)</sub>


<details><summary>Same steps with the MSIX install</summary>

**Before · main · MSIX install**

[![Before · main · MSIX install: Same steps through the MSIX alias on main: the defaults are restored, exit 0](https://github.com/microsoft/winappCli/blob/23fb5480b7913dd29b5e3f6e73157bfe6c11e343/pr-1544/adec495-52411900550/r1-before-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/23fb5480b7913dd29b5e3f6e73157bfe6c11e343/pr-1544/adec495-52411900550/r1-before-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 34 s)](https://github.com/microsoft/winappCli/blob/23fb5480b7913dd29b5e3f6e73157bfe6c11e343/pr-1544/adec495-52411900550/r1-before-msix.mp4?raw=true)</sub>


**After · this PR · MSIX install**

[![After · this PR · MSIX install: Same steps through the MSIX alias on the PR: line-1 error, exit 1](https://github.com/microsoft/winappCli/blob/23fb5480b7913dd29b5e3f6e73157bfe6c11e343/pr-1544/adec495-52411900550/r1-after-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/23fb5480b7913dd29b5e3f6e73157bfe6c11e343/pr-1544/adec495-52411900550/r1-after-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 35 s)](https://github.com/microsoft/winappCli/blob/23fb5480b7913dd29b5e3f6e73157bfe6c11e343/pr-1544/adec495-52411900550/r1-after-msix.mp4?raw=true)</sub>

</details>
</details>

#### Tested live (things CI doesn't check)
<sub>PR build `e13ecfe`, portable exe only. This commit doesn't change packaging, so the MSIX wasn't retested.</sub>

| | Portable exe | MSIX install |
|---|---|---|
| Merge-conflict markers under `packages:`: fails on line 2, exit 1, no `.winapp` | ✅ | – |
| Conflict markers after a first valid entry: fails on line 4, exit 1 (no partial restore) | ✅ | – |
| `{{{ not valid yaml`: fails on line 1, exit 1 | ✅ | – |
| Top-level `description:`/`metadata:` values containing `packages:` above 7 pins: all restored, exit 0 | ✅ | – |
| Valid file with 7 pins (CppWinRT, BuildTools, WindowsAppSDK, WIL, SDK.CPP + x64/arm64) still restores, exit 0 | ✅ | – |
| `version:2.0.250303.1` (no space), which main reads: still rejected on line 3 | ❌ | – |
| Nested `tags:` / `- x` list in a package entry: still rejected on line 5 | ❌ | – |
| `? description` explicit key above valid pins: rejected on line 1 | ❌ | – |
| `%YAML 1.2` then a root-level list: "lists no packages", exit 0 | ❌ | – |

<details><summary>Earlier: Tested live (things CI doesn't check) · `adec495` (full review)</summary>

| | Portable exe | MSIX install |
|---|---|---|
| Invalid winapp.yaml: restore names the file and line, exits 1, installs nothing (main installed the defaults) | ✅ | ✅ |
| `packages: []`: "lists no packages", exit 0, nothing installed | ✅ | ✅ |
| A valid pinned list (WindowsAppSDK 2.7.2, CppWinRT, WIL, SDK.CPP) restores as on main | ✅ | ✅ |
| Valid file with CRLF line endings still restores its pinned version | ✅ | – |
| Entry with a name but no version fails on line 2 | ✅ | – |
| A file with merge-conflict markers fails instead of exiting 0 | ❌ | ❌ |
| `version:2.7.2` / `name:Value` (no space) still restores, as on main | ❌ | ❌ |
| A top-level value containing `packages:` above the list still restores | ❌ | ❌ |
| A nested list under a package entry still restores | ❌ | – |
</details>
