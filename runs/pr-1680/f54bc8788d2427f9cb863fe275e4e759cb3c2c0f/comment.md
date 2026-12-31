<!-- winapp-reviewer v1 -->
### 🤖 AI review · ✅ No blocking findings
**Next →** A maintainer can approve.

<sub>Reviewed `f54bc87` · tested with CI run 53022595943 · AI-generated, maintainers decide</sub>

#### Findings
<sub>Maintainers: tick 👍 / 👎 / 😕 under a finding to rate it. Ratings help tune the reviewer.</sub>

None blocking ✅

<details><summary>⚪ 3 minor finding(s)</summary>

- A deleted element can be shown at the line of an identical sibling. The repeated-declaration check compares whole lines, so it misses a copy whose line changed in the same save: for example a closing tag and the next opening tag sharing one line (`</TextBlock><TextBlock>`), or deleting an unnamed multi-line `<Button>` while spreading the next `<Button>Second</Button>` over three lines. Needs identical opening tags and a rebuild fixes it, so a follow-up issue is enough. Smallest fix: also match the opening text inside edited lines: [`DevToolsAuthored.cpp:321`](https://github.com/microsoft/winappCli/blob/f54bc8788d2427f9cb863fe275e4e759cb3c2c0f/src/winapp-devtools/native/WinApp.DevTools.Native/DevToolsAuthored.cpp#L321) · [`DevToolsAuthored.cpp:334`](https://github.com/microsoft/winappCli/blob/f54bc8788d2427f9cb863fe275e4e759cb3c2c0f/src/winapp-devtools/native/WinApp.DevTools.Native/DevToolsAuthored.cpp#L334) <!-- finding F1 -->
  - [ ] 👍 useful <!-- wr-rate 1 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 1 down -->
  - [ ] 😕 unsure <!-- wr-rate 1 unsure -->
- On a page that redeclares the default `xmlns` on a nested element (for example `<Card xmlns="using:MyApp.Controls" />`), any edit still hides every declaration, as on main. The namespace check ignores scope. It fails safe, but these pages don't get the improvement. Fix: count a prefix as rebound only when its namespaces differ between the built file and the file on disk: [`DevToolsAuthored.cpp:276`](https://github.com/microsoft/winappCli/blob/f54bc8788d2427f9cb863fe275e4e759cb3c2c0f/src/winapp-devtools/native/WinApp.DevTools.Native/DevToolsAuthored.cpp#L276) <sub>Found by 1 of 2 review runs.</sub> <!-- finding F2 -->
  - [ ] 👍 useful <!-- wr-rate 2 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 2 down -->
  - [ ] 😕 unsure <!-- wr-rate 2 unsure -->
- "Not confirmed" still says the whole file changed. Seen live: after editing the counter button's `Content`, `get-source CounterButton` says `MainWindow.xaml changed since the app was built`, while `get-source SubmitButton` in the same file shows `MainWindow.xaml:83-89`. Saying "this declaration changed" would match the new behavior. · [`DevToolsGetSourceCommand.cs:505`](https://github.com/microsoft/winappCli/blob/f54bc8788d2427f9cb863fe275e4e759cb3c2c0f/src/winapp-CLI/WinApp.Cli/Commands/DevToolsGetSourceCommand.cs#L505) <sub>Found by 1 of 2 review runs.</sub> <!-- finding F3 -->
  - [ ] 👍 useful <!-- wr-rate 3 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 3 down -->
  - [ ] 😕 unsure <!-- wr-rate 3 unsure -->
</details>

#### Public surface
No public surface changes.

#### What changed, for the user
![After saving two new lines above the counter button, get-source shows both buttons at their new lines instead of "Not confirmed"](https://github.com/microsoft/winappCli/blob/e67e4fd91fc16502de6bc87b90bd4fd794078cce/pr-1680/f54bc87-53027285037/r2-whatchanged.png?raw=true)

<details><summary>Plain before / after screenshots</summary>

**Before · main**

![main: get-source says Not confirmed for both buttons after the save](https://github.com/microsoft/winappCli/blob/e67e4fd91fc16502de6bc87b90bd4fd794078cce/pr-1680/f54bc87-53027285037/r2-before-term.png?raw=true)

**After · this PR**

![PR: get-source shows MainWindow.xaml:43-48 and 85-91 after the save](https://github.com/microsoft/winappCli/blob/e67e4fd91fc16502de6bc87b90bd4fd794078cce/pr-1680/f54bc87-53027285037/r2-after-term.png?raw=true)
</details>

#### What changed in the code
<sub>🆕 new · ✏️ changed · 🗑️ removed · no tag = unchanged</sub>

```mermaid
flowchart LR
  subgraph BEFORE["Before · main"]
    direction TB
    b_cli["winapp devtools get-source<br/>and DevTools header"] --> b_eng["DevTools engine in the app"]
    b_eng --> b_map["Build line map<br/>(compiler output)"]
    b_eng --> b_hash["Source hash check<br/>🗑️ any change hides the whole file"]:::del
    b_hash --> b_disk["XAML file on disk"]
  end
  subgraph AFTER["After · this PR"]
    direction TB
    a_cli["winapp devtools get-source<br/>and DevTools header"] --> a_eng["DevTools engine in the app"]
    a_eng --> a_map["Build line map<br/>(compiler output)"]
    a_eng --> a_built["🆕 Source text as built<br/>kept at attach"]:::new
    a_eng --> a_cmp["🆕 Compare with build<br/>unchanged start and end lines"]:::new
    a_cmp --> a_disk["XAML file on disk"]
    a_cmp --> a_line["🆕 Current line<br/>shifts untouched elements, hides unsure ones"]:::new
    a_eng --> a_read["✏️ Authored values<br/>read from built text"]:::chg
  end
  BEFORE ~~~ AFTER
  classDef new stroke:#2da44e,stroke-width:3px
  classDef chg stroke:#d4a72c,stroke-width:3px
  classDef del stroke:#cf222e,stroke-width:2px,stroke-dasharray:6 4
```

**How it works now**
- 🆕 `DevToolsAuthored_InitCoordinates`: keeps the XAML text the app was built from (`builtLines`). It keeps it only if the file still matches the build at attach. Otherwise the whole file stays hidden, as before.
- 🆕 `CompareWithBuild`: finds how many lines at the start and end of the file are unchanged. It also notes when the edit opens or closes a comment or CDATA block, and when a namespace prefix now means something else.
- 🆕 `CurrentLine`: maps a built declaration to its line now. It keeps the line if the declaration is in the unchanged start, shifts it if it is in the unchanged end, and returns 0 (Not confirmed) otherwise. It also returns 0 when a copy of the declaration touches the edited lines.
- ✏️ `DevToolsAuthored_ReadElement` / `DevToolsAuthored_Locate`: used to return Stale when the file's hash differed. Now they return Stale only when `CurrentLine` says so. The line they report is the current one, and authored values come from the built text.
- ✏️ Per-file cache: the global hash cache (`g_sourceStamps`) is replaced by a cached comparison result on each file, still refreshed by write time and size.
- ✏️ `ReadLines`: a lone carriage return now ends a line, as it does for the XAML compiler.

<details><summary><b>How it flows</b> · 🗑️ whole-file hash check · 🆕 compare with the built text · 🆕 shift or hide each element · ✏️ get-source prints the current line</summary>

**Before · main**

```mermaid
sequenceDiagram
  participant U as Developer
  participant C as winapp devtools get-source
  participant E as DevTools engine
  participant F as MainWindow.xaml
  U->>F: saves an edit (no rebuild)
  U->>C: get-source CounterButton
  C->>E: read element source
  E->>F: hash the whole file
  E-->>C: 🗑️ hash differs → Stale for every element
  C-->>U: Not confirmed: MainWindow.xaml changed since the app was built
```

**After · this PR**

```mermaid
sequenceDiagram
  participant U as Developer
  participant C as winapp devtools get-source
  participant E as DevTools engine
  participant F as MainWindow.xaml
  U->>F: saves an edit (no rebuild)
  U->>C: get-source CounterButton
  C->>E: read element source
  E->>F: 🆕 read lines, compare with the built text
  E->>E: 🆕 find unchanged start and end lines
  E->>E: 🆕 element untouched? shift its line; edited or unsure? Stale
  E-->>C: ✏️ line 43-48, text from the built source
  C-->>U: MainWindow.xaml:43-48
```
</details>

<details><summary><b>💡 Explain it simply</b></summary>

DevTools shows where each element of your running app is declared in its XAML file. Before, if you saved any change to that file without rebuilding, even a comment at the end, DevTools stopped showing locations for every element in the file. It did this so it would never point at the wrong line. Now DevTools remembers the file as it was when the app was built. It finds the lines at the top and bottom that you didn't touch, and keeps showing those elements, moving their line numbers when you add or remove lines above them. Anything you edited, or anything it can't be sure about, still says "Not confirmed" until you rebuild.
</details>

#### Before → after · recorded live
<sub>Same steps on `main` and on this PR, portable exe</sub>

**Before · main · portable exe**

[![Before · main · portable exe: get-source CounterButton (41-46), save two lines above it, get-source CounterButton and SubmitButton: both 'Not confirmed: MainWindow.xaml changed since the app was built'](https://github.com/microsoft/winappCli/blob/e67e4fd91fc16502de6bc87b90bd4fd794078cce/pr-1680/f54bc87-53027285037/r2-before.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/e67e4fd91fc16502de6bc87b90bd4fd794078cce/pr-1680/f54bc87-53027285037/r2-before.mp4?raw=true)
<sub>▶ [Full recording (MP4, 38 s)](https://github.com/microsoft/winappCli/blob/e67e4fd91fc16502de6bc87b90bd4fd794078cce/pr-1680/f54bc87-53027285037/r2-before.mp4?raw=true)</sub>


**After · this PR · portable exe**

[![After · this PR · portable exe: Same steps: after the save, CounterButton shows MainWindow.xaml:43-48 and SubmitButton 85-91 with their XAML](https://github.com/microsoft/winappCli/blob/e67e4fd91fc16502de6bc87b90bd4fd794078cce/pr-1680/f54bc87-53027285037/r2-after.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/e67e4fd91fc16502de6bc87b90bd4fd794078cce/pr-1680/f54bc87-53027285037/r2-after.mp4?raw=true)
<sub>▶ [Full recording (MP4, 33 s)](https://github.com/microsoft/winappCli/blob/e67e4fd91fc16502de6bc87b90bd4fd794078cce/pr-1680/f54bc87-53027285037/r2-after.mp4?raw=true)</sub>


<details><summary>Same steps with the MSIX install</summary>

**Before · main · MSIX install**

[![Before · main · MSIX install: Same steps with the main MSIX winapp alias: both buttons 'Not confirmed' after the save](https://github.com/microsoft/winappCli/blob/e67e4fd91fc16502de6bc87b90bd4fd794078cce/pr-1680/f54bc87-53027285037/r2-before-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/e67e4fd91fc16502de6bc87b90bd4fd794078cce/pr-1680/f54bc87-53027285037/r2-before-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 32 s)](https://github.com/microsoft/winappCli/blob/e67e4fd91fc16502de6bc87b90bd4fd794078cce/pr-1680/f54bc87-53027285037/r2-before-msix.mp4?raw=true)</sub>


**After · this PR · MSIX install**

[![After · this PR · MSIX install: Same steps with the PR MSIX winapp alias: CounterButton 43-48, SubmitButton 85-91 after the save](https://github.com/microsoft/winappCli/blob/e67e4fd91fc16502de6bc87b90bd4fd794078cce/pr-1680/f54bc87-53027285037/r2-after-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/e67e4fd91fc16502de6bc87b90bd4fd794078cce/pr-1680/f54bc87-53027285037/r2-after-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 32 s)](https://github.com/microsoft/winappCli/blob/e67e4fd91fc16502de6bc87b90bd4fd794078cce/pr-1680/f54bc87-53027285037/r2-after-msix.mp4?raw=true)</sub>

</details>

#### Tested live (things CI doesn't check)
| | Portable exe | MSIX install |
|---|---|---|
| Before any edit, `get-source CounterButton` shows `MainWindow.xaml:41-46` | ✅ | ✅ |
| Comment added at the end of `MainWindow.xaml`: `get-source CounterButton` still shows `41-46` (main: "Not confirmed") | ✅ | ✅ |
| Two lines added above the counter (no rebuild): CounterButton `43-48`, title bar `20` (main: all hidden) | ✅ | ✅ |
| Same edit: SubmitButton further down shows `85-91` (main: "Not confirmed") | ✅ | ✅ |
| Counter button's own `Content` edited: only CounterButton says "Not confirmed"; CounterText `47-51` and SubmitButton `83-89` stay | ✅ | – |
| Restoring the original file brings back `41-46` | ✅ | – |
| MSIX installs and the `winapp` alias runs each build | – | ✅ |
| Tags sharing a line (minor finding 1) | – | – |
