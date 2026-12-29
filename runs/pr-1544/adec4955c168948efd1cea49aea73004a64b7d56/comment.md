<!-- winapp-reviewer v1 -->
### 🤖 AI review · ⚠️ 1 blocking finding
**Next →** @nmetulev fix 1 finding. Maintainers: nothing yet.

<sub>Reviewed `adec495` · tested with CI run 50401563089 · AI-generated, maintainers decide</sub>

#### Findings
<sub>Maintainers: tick 👍 / 👎 / 😕 under a finding to rate it. Ratings help tune the reviewer.</sub>

**🟠 Blocking** · A winapp.yaml with merge-conflict markers still passes, and restore exits 0 with nothing restored · [`ConfigService.cs:187`](https://github.com/microsoft/winappCli/blob/adec4955c168948efd1cea49aea73004a64b7d56/src/winapp-CLI/WinApp.Cli/Services/ConfigService.cs#L187-L198) <!-- finding F1 -->
<details><summary>Show me · why it matters · smallest fix</summary>

![PR build: a winapp.yaml with unresolved merge-conflict markers prints "lists no packages", exits 0, and creates no workspace](https://github.com/microsoft/winappCli/blob/23fb5480b7913dd29b5e3f6e73157bfe6c11e343/pr-1544/adec495-52411900550/r1-finding-1.png?raw=true)

The new check only rejects top-level lines that look like a misspelled `packages` key. Any other top-level line it doesn't recognize (conflict markers, `{{{ not yaml`) ends the `packages:` section, and the entries under it are skipped without an error.

```console
> Get-Content winapp.yaml
packages:
<<<<<<< HEAD
  - name: Microsoft.WindowsAppSDK
    version: 2.7.2
=======
  - name: Microsoft.WindowsAppSDK
    version: 2.8.0
>>>>>>> feature
> winapp restore
📝 ...\winapp.yaml lists no packages. Nothing to restore.
> $LASTEXITCODE
0
```
Expected: `❌ Can't read ...\winapp.yaml, line 2: ...` and exit code 1. I got the same result with the portable exe and the MSIX. A file containing only `{{{ not valid yaml` behaves the same way. If the conflict comes after a first entry, only that entry is restored, again with exit code 0.

**Why it matters:** This PR promises that a file winapp can't read fails with its path and line. Branches that each bump SDK pins often leave merge conflicts in this file. In that case, a build script or CI run gets "success" and no SDK packages, and the message says the file is empty when it lists two pins. Main restored the default packages here, so the PR is an improvement, but this case is still a silent success.

**Smallest fix:** In `FindFormatError`, a top-level line outside `packages:` is currently treated as an "other key" whatever it contains. Accept it only if it is one of these:
- a `key:` line, with quoted keys and `$schema` still allowed (don't reuse `IsKeyLine`, which would reject them);
- a `- ` item under a non-packages key;
- a `---`/`...` marker.

Otherwise return `line N: expected a 'key:' line`. Add the conflict example above as a test.
</details>

- [ ] 👍 useful <!-- wr-rate 1 up -->
- [ ] 👎 wrong or noise <!-- wr-rate 1 down -->
- [ ] 😕 unsure <!-- wr-rate 1 unsure -->


<details><summary>⚪ 4 minor findings</summary>

- Some files that restore on main are now rejected when there's no space after the colon. Examples: `version:2.7.2` gets `line 3: expected 'name:' or 'version:'`, and `name:Value` gets the same error on line 2. Both errors point at a line that does contain the key. Both cases were checked live. The fix: accept the prefix the way `Parse` does, or say "add a space after ':'". [`ConfigService.cs:327`](https://github.com/microsoft/winappCli/blob/adec4955c168948efd1cea49aea73004a64b7d56/src/winapp-CLI/WinApp.Cli/Services/ConfigService.cs#L327) <!-- finding F2 -->
  - [ ] 👍 useful <!-- wr-rate 2 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 2 down -->
  - [ ] 😕 unsure <!-- wr-rate 2 unsure -->
- A list nested inside a package entry (`tags:` / `- x`) is read as a new entry and fails with `line 5: expected 'name:' or 'version:'`, though `Parse` reads the package fine. The fix: only treat `- ` as a new entry at the entries' own indentation. [`ConfigService.cs:228`](https://github.com/microsoft/winappCli/blob/adec4955c168948efd1cea49aea73004a64b7d56/src/winapp-CLI/WinApp.Cli/Services/ConfigService.cs#L228) <!-- finding F3 -->
  - [ ] 👍 useful <!-- wr-rate 3 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 3 down -->
  - [ ] 😕 unsure <!-- wr-rate 3 unsure -->
- A top-level value containing `packages:` makes restore fail with `line 1: expected 'packages:'` and exit code 1. Examples are `description: "Build settings, packages: pinned"` and `metadata: {packages: internal}`, both checked live. The cause is the inline-map scan, which matches anywhere in the line. The fix: run that scan only when the line starts with `{`. [`ConfigService.cs:300`](https://github.com/microsoft/winappCli/blob/adec4955c168948efd1cea49aea73004a64b7d56/src/winapp-CLI/WinApp.Cli/Services/ConfigService.cs#L300) <!-- finding F4 -->
  - [ ] 👍 useful <!-- wr-rate 4 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 4 down -->
  - [ ] 😕 unsure <!-- wr-rate 4 unsure -->
- The fixed hint "Indent each package under 'packages:'…" is added to every error, including ones it doesn't fit. Examples: a misspelled key, a repeated `version`, and `packages: []` followed by entries, where the message then gives two different instructions. The fix: drop the hint, or use a neutral wording. [`WorkspaceSetupService.cs:107`](https://github.com/microsoft/winappCli/blob/adec4955c168948efd1cea49aea73004a64b7d56/src/winapp-CLI/WinApp.Cli/Services/WorkspaceSetupService.cs#L107) <!-- finding F5 --> <sub>Found by 1 of 2 review runs.</sub>
  - [ ] 👍 useful <!-- wr-rate 5 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 5 down -->
  - [ ] 😕 unsure <!-- wr-rate 5 unsure -->
</details>

#### What changed, for the user
![winapp restore on an invalid winapp.yaml: main restores the default packages and exits 0; the PR names the file and line and exits 1](https://github.com/microsoft/winappCli/blob/23fb5480b7913dd29b5e3f6e73157bfe6c11e343/pr-1544/adec495-52411900550/r1-whatchanged.png?raw=true)

<details><summary>Plain before / after screenshots</summary>

**Before · main**

![main: "Nothing to restore", then the default packages are restored, exit 0](https://github.com/microsoft/winappCli/blob/23fb5480b7913dd29b5e3f6e73157bfe6c11e343/pr-1544/adec495-52411900550/r1-before-term.png?raw=true)

**After · this PR**

![PR: "Can't read ... line 1", exit 1, no .winapp folder](https://github.com/microsoft/winappCli/blob/23fb5480b7913dd29b5e3f6e73157bfe6c11e343/pr-1544/adec495-52411900550/r1-after-term.png?raw=true)
</details>

#### What changed in the code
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

#### Tested live (things CI doesn't check)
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
