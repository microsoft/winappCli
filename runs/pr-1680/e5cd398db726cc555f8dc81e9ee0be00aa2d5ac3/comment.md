<!-- winapp-reviewer v1 -->
### 🤖 AI review · ✅ No blocking findings
**Next →** A maintainer can approve.

<sub>Reviewed `e5cd398` · re-checked the changes since `f54bc87` · AI-generated, maintainers decide</sub>

This PR changes what DevTools shows after you save a XAML file while the app is running. Before, it hid the line number of every element in the file. Now it hides only the elements near your edit; elements above keep their line, and elements below follow theirs. Two minor items are open. The fixes in this PR were tested live on the PR build at `e5cd398`; the full before → after run on `main` and the MSIX is from `f54bc87`.

<details><summary>Since the last review (`f54bc87` → `e5cd398`)</summary>

The new commit looks for identical copies of an element by their opening tag inside the edited text, not by whole lines. Elements above an edit now skip the namespace check. The "Not confirmed" message now names the declaration instead of the whole file.

| Earlier finding | Status |
|---|---|
| A deleted element can be shown at the line of an identical sibling | ✅ fixed: the copy check now finds tags that share a line or were spread over more lines. Seen live: the deleted twin says "Not confirmed" ([`DevToolsAuthored.cpp:379`](https://github.com/microsoft/winappCli/blob/e5cd398db726cc555f8dc81e9ee0be00aa2d5ac3/src/winapp-devtools/native/WinApp.DevTools.Native/DevToolsAuthored.cpp#L379)) |
| A page that redeclares the default `xmlns` hides every declaration on any edit | still open, narrowed: elements above the edit are shown now; elements below it are still hidden ([`DevToolsAuthored.cpp:399`](https://github.com/microsoft/winappCli/blob/e5cd398db726cc555f8dc81e9ee0be00aa2d5ac3/src/winapp-devtools/native/WinApp.DevTools.Native/DevToolsAuthored.cpp#L399)) |
| "Not confirmed" says the whole file changed | ✅ fixed: now "this declaration in MainWindow.xaml may have changed since the app was built". Seen live ([`DevToolsGetSourceCommand.cs:505`](https://github.com/microsoft/winappCli/blob/e5cd398db726cc555f8dc81e9ee0be00aa2d5ac3/src/winapp-CLI/WinApp.Cli/Commands/DevToolsGetSourceCommand.cs#L505)) |

![After deleting one of two identical TextBlock tags, get-source says Not confirmed for it, while elements above and below keep correct lines](https://github.com/microsoft/winappCli/blob/0c7b10a251941b85cc15142fdc9f76a529500d25/pr-1680/e5cd398-53045275467/r1-finding-1.png?raw=true)
</details>

#### Findings
<sub>Maintainers: tick 👍 / 👎 / 😕 under a finding to rate it. Ratings help tune the reviewer.</sub>

None blocking ✅

<details><summary>⚪ 2 minor finding(s)</summary>

- On a page that redeclares the default `xmlns` on a nested element (for example `<Card xmlns="using:MyApp.Controls" />`), an edit still hides every element **below** it, even ones outside that nested element. Elements above the edit are now shown. It fails safe, but these pages get less of the improvement. Fix: count a prefix as rebound only when its namespaces differ between the built file and the file on disk: [`DevToolsAuthored.cpp:339`](https://github.com/microsoft/winappCli/blob/e5cd398db726cc555f8dc81e9ee0be00aa2d5ac3/src/winapp-devtools/native/WinApp.DevTools.Native/DevToolsAuthored.cpp#L339) · [`DevToolsAuthored.cpp:401`](https://github.com/microsoft/winappCli/blob/e5cd398db726cc555f8dc81e9ee0be00aa2d5ac3/src/winapp-devtools/native/WinApp.DevTools.Native/DevToolsAuthored.cpp#L401) <!-- finding F2 -->
  - [ ] 👍 useful <!-- wr-rate 2 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 2 down -->
  - [ ] 😕 unsure <!-- wr-rate 2 unsure -->
- The new test "an element moved into another default namespace is hidden" doesn't test the namespace check. Its `shown(5) == 0` passes because line 5 is inside the edited part, so the element is hidden before the namespace check runs. Deleting that check would still pass the test. Fix: keep the element in the unchanged bottom part and change only the `xmlns` on an element above it, for example build `<Grid xmlns='using:Xaml'>, a, <Card>, b, </Card>, </Grid>` and save it with `<Card xmlns='using:App'>`; expect `shown(4) == 0`: [`authored-tests.cpp:958`](https://github.com/microsoft/winappCli/blob/e5cd398db726cc555f8dc81e9ee0be00aa2d5ac3/src/winapp-devtools/test/authored-tests.cpp#L958) <sub>New since `f54bc87`.</sub> <!-- finding F4 -->
  - [ ] 👍 useful <!-- wr-rate 4 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 4 down -->
  - [ ] 😕 unsure <!-- wr-rate 4 unsure -->
</details>

#### Public surface
<sub>From the review of `f54bc87` · This push only rewords a message; no command, option or output field changed.</sub>
No public surface changes.

#### What changed, for the user
<sub>From the review of `f54bc87` · This push didn't change the main user flow shown earlier (a comment or lines added above an element).</sub>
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
    b_cli["winapp devtools get-source"] --> b_engine["DevTools engine<br/>(in the app)"]
    b_engine --> b_stamp["Source file check<br/>file changed? → hide every element"]
    b_stamp --> b_disk["XAML file on disk"]
    b_cli --> b_msg["Message: file changed<br/>since the app was built"]
  end
  subgraph AFTER["After · this PR"]
    direction TB
    a_cli["winapp devtools get-source"] --> a_engine["DevTools engine<br/>(in the app)"]
    a_engine --> a_cmp["🆕 Compare with build<br/>unchanged top and bottom lines"]:::new
    a_cmp --> a_built["🆕 Copy of the XAML<br/>the app was built from"]:::new
    a_cmp --> a_disk["XAML file on disk"]
    a_engine --> a_line["🆕 Current line<br/>hide only edited part, copies,<br/>rebound namespaces"]:::new
    a_cli --> a_msg["✏️ Message: this declaration<br/>may have changed"]:::chg
  end
  BEFORE ~~~ AFTER
  classDef new stroke:#2da44e,stroke-width:3px
  classDef chg stroke:#d4a72c,stroke-width:3px
  classDef del stroke:#cf222e,stroke-width:2px,stroke-dasharray:6 4
```

**How it works now**
- ✏️ DevTools engine: any change to the file hid every element → it keeps the text the app was built from and finds the lines the file still starts and ends with (`CompareWithBuild`).
- 🆕 `CurrentLine`: an element whose opening tag is wholly in the unchanged top keeps its line; one in the unchanged bottom gets its line moved by the size change; anything touching the edit is hidden.
- 🆕 Copy check (`OpeningTags`, `HasCopyTouching`): if an identical opening tag, ignoring whitespace, overlaps the edited text in either version of the file, the element is hidden, so a deleted twin never points at the other one.
- 🆕 Namespace and comment checks: an edit that opens or closes a comment or CDATA hides everything below it; a namespace prefix that means more than one thing hides elements below the edit that use it.
- ✏️ `DevToolsGetSourceCommand`: "MainWindow.xaml changed since the app was built" → "this declaration in MainWindow.xaml may have changed since the app was built".

#### Before → after · recorded live
<sub>This PR at `e5cd398`, portable exe: the sample with two identical `<TextBlock>` tags. Delete the first one, spread the second over three lines and save, then run `get-source` on the deleted one, an element above and an element below the edit</sub>

**After · this PR · portable exe**

[![After · this PR · portable exe: Sample app with two identical TextBlock tags; get-source on the first shows MainWindow.xaml:39; save the file with it deleted and the second spread over 3 lines; get-source on it says 'Not confirmed: this declaration in MainWindow.xaml may have changed'; PageTitle stays 29-32; SubmitButton moves to 87-93](https://github.com/microsoft/winappCli/blob/0c7b10a251941b85cc15142fdc9f76a529500d25/pr-1680/e5cd398-53045275467/r1-after.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/0c7b10a251941b85cc15142fdc9f76a529500d25/pr-1680/e5cd398-53045275467/r1-after.mp4?raw=true)
<sub>▶ [Full recording (MP4, 42 s)](https://github.com/microsoft/winappCli/blob/0c7b10a251941b85cc15142fdc9f76a529500d25/pr-1680/e5cd398-53045275467/r1-after.mp4?raw=true)</sub>

<details><summary>Earlier: Before → after · recorded live · `f54bc87` (full review)</summary>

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
</details>

#### Tested live (things CI doesn't check)
<sub>This PR at `e5cd398`, portable exe only (these commits don't change packaging)</sub>

| | Portable exe | MSIX install |
|---|---|---|
| Delete one of two identical `<TextBlock>` tags and spread the other over 3 lines: the deleted one says "Not confirmed" (was `MainWindow.xaml:39`) | ✅ | – |
| The message reads "this declaration in MainWindow.xaml may have changed since the app was built" | ✅ | – |
| Same edit: `PageTitle` above it still shows `MainWindow.xaml:29-32` | ✅ | – |
| Same edit: `SubmitButton` below it moves to `87-93` (was `88-94`), `CounterButton` to `45-50` (was `46-51`) | ✅ | – |
| Restoring the file brings back `MainWindow.xaml:39` | ✅ | – |

<details><summary>Earlier: Tested live (things CI doesn't check) · `f54bc87` (full review)</summary>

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
</details>
