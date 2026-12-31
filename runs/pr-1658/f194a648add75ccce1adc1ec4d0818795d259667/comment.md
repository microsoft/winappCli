<!-- winapp-reviewer v1 -->
### 🤖 AI review · ✅ No blocking findings
**Next →** A maintainer checks the 1 🟡 item below, then can approve.

<sub>Reviewed `f194a64` · tested with CI run 52846962319 · AI-generated, maintainers decide</sub>

#### Findings
<sub>Maintainers: tick 👍 / 👎 / 😕 under a finding to rate it. Ratings help tune the reviewer.</sub>

None blocking ✅

**🟡 Needs a human check** · `get-source` keeps more PDB files open, which can block rebuilding a library of a packaged app · [`ReactorPdb.cs:83`](https://github.com/microsoft/winappCli/blob/f194a648add75ccce1adc1ec4d0818795d259667/src/winapp-devtools/agent/WinApp.DevTools.Managed/ReactorPdb.cs#L83) <!-- finding F1 -->
<details><summary>Show me · why it matters · smallest fix</summary>

**What is wrong:** to answer `get-source`, the in-app agent now reads the compiler's hashes from every loaded assembly that references Reactor (`CallSiteHashes`). On the way, `ReadCompiledHashes` also opens each assembly's PDB to fill `Shared` ([lines 97-101](https://github.com/microsoft/winappCli/blob/f194a648add75ccce1adc1ec4d0818795d259667/src/winapp-devtools/agent/WinApp.DevTools.Managed/ReactorPdb.cs#L97-L101)), which `CallSiteHashes` never uses. The PDB readers stay cached for the life of the app, and `File.OpenRead` lets no one else write the file.

```console
# packaged app, solution also has a library project "Widgets" that uses Reactor
> winapp run .
> winapp devtools get-source "<Counter>/Button"
# edit Widgets, build again while the app is still running
expected: the build writes obj\...\Widgets.pdb
possible: the build fails because the app holds Widgets.pdb open
```

**Why it matters:** a rebuild in the edit loop can fail until the app is closed. It only happens for packaged runs, where the agent finds PDBs at their build path. The app's own PDB is already held this way on `main`, by `inspect`, `get-property` and `get-state`. What's new is the other Reactor-referencing libraries.

**Smallest fix:** don't open the PDB when only the hashes are needed. For example, compute `Shared` only for `CompiledHashes`, or open PDB streams with `FileShare.ReadWrite | FileShare.Delete`.

Why it isn't marked blocking: it wasn't reproduced live, because packaged runs aren't possible in this test environment. The reviewers also disagreed on severity: one said it's real, another said it's mostly pre-existing and medium at most.

<sub>Found by 1 of 2 review runs.</sub>
</details>

- [ ] 👍 useful <!-- wr-rate 1 up -->
- [ ] 👎 wrong or noise <!-- wr-rate 1 down -->
- [ ] 😕 unsure <!-- wr-rate 1 unsure -->


<details><summary>⚪ 1 minor finding</summary>

- Applied Hot Reload edits in very short C# files (64 characters or fewer) still show as changed. Files that short get no content hash ([`DevToolsContentHash.h:40`](https://github.com/microsoft/winappCli/blob/f194a648add75ccce1adc1ec4d0818795d259667/src/winapp-devtools/native/WinApp.DevTools.Native/DevToolsContentHash.h#L40)), so the check falls back to the file's write time ([`DevToolsAuthored.cpp:546`](https://github.com/microsoft/winappCli/blob/f194a648add75ccce1adc1ec4d0818795d259667/src/winapp-devtools/native/WinApp.DevTools.Native/DevToolsAuthored.cpp#L546)). In that case `get-source` warns and `comments add` refuses even though the edit was applied. The message still says "may", and the PR body lists this case. A follow-up could hash short inputs too. <sub>Found by 1 of 2 review runs.</sub> <!-- finding F2 -->
  - [ ] 👍 useful <!-- wr-rate 2 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 2 down -->
  - [ ] 😕 unsure <!-- wr-rate 2 unsure -->
</details>

#### What changed, for the user
![After a Hot Reload edit fails to compile, get-source now warns and comments add refuses the stale line](https://github.com/microsoft/winappCli/blob/848617d39f525a9c0d566922bb4f98b552006960/pr-1658/f194a64-52859921845/r1-whatchanged.png?raw=true)

<details><summary>Plain before / after screenshots</summary>

**Before · main**

![main: get-source shows the broken line with no warning, and comments add adds the comment](https://github.com/microsoft/winappCli/blob/848617d39f525a9c0d566922bb4f98b552006960/pr-1658/f194a64-52859921845/r1-before-term.png?raw=true)

**After · this PR**

![PR: get-source warns that line 14 may no longer hold the Button call, and comments add refuses](https://github.com/microsoft/winappCli/blob/848617d39f525a9c0d566922bb4f98b552006960/pr-1658/f194a64-52859921845/r1-after-term.png?raw=true)
</details>

#### What changed in the code
<sub>🆕 new · ✏️ changed · 🗑️ removed · no tag = unchanged</sub>

```mermaid
flowchart LR
  subgraph BEFORE["Before · main"]
    direction TB
    b_cli["winapp devtools get-source<br/>/ comments add"] --> b_eng["DevTools engine<br/>(in the app)"]
    b_eng --> b_read["C# source reader"]
    b_read --> b_time["File write time vs<br/>build time"]
    b_eng --> b_hr["🗑️ Hot Reload timestamp<br/>(hotReloadedAt)"]:::del
    b_hr --> b_time
  end
  subgraph AFTER["After · this PR"]
    direction TB
    a_cli["✏️ winapp devtools get-source<br/>/ comments add<br/>message says 'may'"]:::chg --> a_eng["DevTools engine<br/>(in the app)"]
    a_eng --> a_op["🆕 reactorcompiled request"]:::new
    a_op --> a_agent["✏️ Managed agent<br/>reads compiled hashes<br/>from the app's PDBs"]:::chg
    a_eng --> a_read["✏️ C# source reader<br/>compares file hash<br/>with compiled hashes"]:::chg
    a_read --> a_time["File write time vs<br/>build time (fallback)"]
  end
  BEFORE ~~~ AFTER
  classDef new stroke:#2da44e,stroke-width:3px
  classDef chg stroke:#d4a72c,stroke-width:3px
  classDef del stroke:#cf222e,stroke-width:2px,stroke-dasharray:6 4
```

<details><summary><b>How it flows</b> · 🗑️ Hot Reload timestamp no longer decides · 🆕 engine asks the app for the hashes it was compiled from · ✏️ file hash compared with them · ✏️ message says "may"</summary>

**Before · main**

```mermaid
sequenceDiagram
  actor Dev
  participant CLI as winapp CLI
  participant Eng as DevTools engine
  participant Disk as App.cs on disk
  Dev->>Disk: save edit (Hot Reload tries to apply it)
  Eng->>Eng: 🗑️ any Hot Reload event sets hotReloadedAt, even a failed one
  Dev->>CLI: devtools get-source "<App>/Button"
  CLI->>Eng: source of the call site
  Eng->>Disk: read line 14 + write time
  Eng->>Eng: stale only if written after build AND after hotReloadedAt
  Eng-->>CLI: broken line, no warning
  CLI-->>Dev: shows code the app is not running
```

**After · this PR**

```mermaid
sequenceDiagram
  actor Dev
  participant CLI as winapp CLI
  participant Eng as DevTools engine
  participant Agent as Managed agent
  participant Disk as App.cs on disk
  Dev->>Disk: save edit (Hot Reload tries to apply it)
  Dev->>CLI: devtools get-source "<App>/Button"
  CLI->>Eng: source of the call site
  Eng->>Agent: 🆕 reactorcompiled: hashes of App.cs the app was compiled from
  Agent-->>Eng: 🆕 content hashes from the PDBs (build + applied Hot Reload)
  Eng->>Disk: ✏️ hash the file; compare with those hashes
  Eng-->>CLI: ✏️ stale when no hash matches (write time only if no hash)
  CLI-->>Dev: ✏️ "line 14 may no longer hold…" / comments add refuses
```
</details>

<details><summary><b>💡 Explain it simply</b></summary>

`winapp devtools get-source` shows the C# line behind a control in a running Reactor app. Before, it guessed whether that line was out of date from file times. So when you saved an edit that didn't compile, Hot Reload skipped it, but get-source showed the new, broken line as if the app ran it, and `comments add` pinned a comment to it. Now the app reports the content hash of each version of the file it was compiled from, and winapp compares the file on disk with those hashes. If none match, get-source warns and `comments add` refuses. An edit Hot Reload did apply, or a resave with no changes, no longer gets a false warning.
</details>

#### Before → after · recorded live
<sub>Same steps on `main` and on this PR, portable exe</sub>

**Before · main · portable exe**

[![Before · main · portable exe: Edit Count-Total (applied), save a broken edit, run get-source (no warning, broken line) and comments add (Added comment)](https://github.com/microsoft/winappCli/blob/848617d39f525a9c0d566922bb4f98b552006960/pr-1658/f194a64-52859921845/r1-before.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/848617d39f525a9c0d566922bb4f98b552006960/pr-1658/f194a64-52859921845/r1-before.mp4?raw=true)
<sub>▶ [Full recording (MP4, 29 s)](https://github.com/microsoft/winappCli/blob/848617d39f525a9c0d566922bb4f98b552006960/pr-1658/f194a64-52859921845/r1-before.mp4?raw=true)</sub>


**After · this PR · portable exe**

[![After · this PR · portable exe: Same steps: get-source warns 'may no longer hold the Button call'; comments add refuses with an error](https://github.com/microsoft/winappCli/blob/848617d39f525a9c0d566922bb4f98b552006960/pr-1658/f194a64-52859921845/r1-after.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/848617d39f525a9c0d566922bb4f98b552006960/pr-1658/f194a64-52859921845/r1-after.mp4?raw=true)
<sub>▶ [Full recording (MP4, 30 s)](https://github.com/microsoft/winappCli/blob/848617d39f525a9c0d566922bb4f98b552006960/pr-1658/f194a64-52859921845/r1-after.mp4?raw=true)</sub>


<details><summary>Same steps with the MSIX install</summary>

**Before · main · MSIX install**

[![Before · main · MSIX install: Same steps with the main MSIX winapp alias: no warning, comment added](https://github.com/microsoft/winappCli/blob/848617d39f525a9c0d566922bb4f98b552006960/pr-1658/f194a64-52859921845/r1-before-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/848617d39f525a9c0d566922bb4f98b552006960/pr-1658/f194a64-52859921845/r1-before-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 29 s)](https://github.com/microsoft/winappCli/blob/848617d39f525a9c0d566922bb4f98b552006960/pr-1658/f194a64-52859921845/r1-before-msix.mp4?raw=true)</sub>


**After · this PR · MSIX install**

[![After · this PR · MSIX install: Same steps with the PR MSIX winapp alias: warning shown, comments add refuses](https://github.com/microsoft/winappCli/blob/848617d39f525a9c0d566922bb4f98b552006960/pr-1658/f194a64-52859921845/r1-after-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/848617d39f525a9c0d566922bb4f98b552006960/pr-1658/f194a64-52859921845/r1-after-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 30 s)](https://github.com/microsoft/winappCli/blob/848617d39f525a9c0d566922bb4f98b552006960/pr-1658/f194a64-52859921845/r1-after-msix.mp4?raw=true)</sub>

</details>

#### Tested live (things CI doesn't check)
| | Portable exe | MSIX install |
|---|---|---|
| After an edit that doesn't compile (even 0.3 s after an applied Hot Reload), get-source warns the line may be stale (main: no warning) | ✅ | ✅ |
| Same state: `get-source --json` reports `"authoredState": "stale"` (main: `"available"`) | ✅ | ✅ |
| `comments add` refuses the stale line (main: adds the comment) | ✅ | ✅ |
| An edit Hot Reload applied shows no warning (main: false warning) | ✅ | ✅ |
| Resaving unchanged text shows no warning (main: false warning) | ✅ | ✅ |
| PR MSIX installs and its `winapp` alias runs the PR build | – | ✅ |
| Packaged app run | – | – |

<sub>Test app: a Reactor app run unpackaged with `winapp run --watch --devtools on`. Packaged runs aren't possible in this test environment.</sub>
