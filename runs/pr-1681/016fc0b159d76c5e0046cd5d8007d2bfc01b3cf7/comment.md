<!-- winapp-reviewer v1 -->
### 🤖 AI review · ✅ No blocking findings
**Next →** A maintainer can approve.

<sub>Reviewed `016fc0b` · re-checked the changes since `f1f8a17` · AI-generated, maintainers decide</sub>

This PR stops `winapp devtools set-property` from crashing the inspected app when `MinWidth`, `MinHeight`, `ItemWidth`, `ItemHeight` or `OpenPaneLength` is set to `Infinity`, or to a number too large for WinUI to store, such as `1e39`. DevTools now refuses the value with an error, and the app keeps running. Nothing blocks. The PR build's portable exe was tested live on `016fc0b`, and the earlier before → after test on `f1f8a17` still applies.

<details><summary>Since the last review (`f1f8a17` → `016fc0b`)</summary>

The new commit checks the value after converting it to `float`, the type WinUI stores sizes as. So `1e39` is now refused like `Infinity`, while `3e38` is still allowed through. Tests for `1e39` (as `Double` and as `Single`) and `3e38` were added.

| Earlier finding | Status |
|---|---|
| None (the last review found nothing) | – |
</details>

#### Findings
<sub>Maintainers: tick 👍 / 👎 / 😕 under a finding to rate it. Ratings help tune the reviewer.</sub>

None blocking ✅

<details><summary>⚪ 1 minor finding</summary>

- `MinWidth 3e38` is let through, but on a `TextBox` it still crashes the app with `0xc000027b`, the same as on `main`. The PR notes say "3e38 is accepted for `MinWidth`". The check allows the value, but the app doesn't survive it. This is the open size-limit question the PR already names under "Still open", and this PR doesn't add a new way to trigger it. Optional: change that note and add `MinWidth` to the size-limit follow-up issue. Live: `winapp devtools set-property TextInput MinWidth 3e38 -a <pid>` → "the write was accepted, but the value could not be read back", then the app exits (Application Error 1000 in `Microsoft.UI.Xaml.dll`). [`DevToolsInspectorAcceptance.h:59`](https://github.com/microsoft/winappCli/blob/016fc0b159d76c5e0046cd5d8007d2bfc01b3cf7/src/winapp-devtools/native/WinApp.DevTools.Native/DevToolsInspectorAcceptance.h#L59) <!-- finding F1 -->
  - [ ] 👍 useful <!-- wr-rate 1 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 1 down -->
  - [ ] 😕 unsure <!-- wr-rate 1 unsure -->
</details>

#### Public surface
<sub>From the review of `f1f8a17` · the new commit changes no command, option or output field</sub>
| | What | Breaking? |
|---|---|---|
| ✏️ Changed | `winapp devtools set-property` and the inspector window: `Infinity` (also `inf`, `1e999`) for `MinWidth`, `MinHeight`, `ItemWidth`, `ItemHeight` and `OpenPaneLength` was accepted and crashed the app → now refused with exit code 1 and "must be a finite number of 0 or more" | no |

#### What changed, for the user
<sub>From the review of `f1f8a17` · this push didn't change what users see for Infinity; 1e39 now gets the same error</sub>
![On main, setting MinWidth to Infinity crashes the app; on this PR, DevTools refuses it and the app keeps running](https://github.com/microsoft/winappCli/blob/01404a2d6be2ebce393bb10c5f4609218c2e416d/pr-1681/f1f8a17-53023351987/r1-whatchanged.png?raw=true)

<details><summary>Plain before / after screenshots</summary>

**Before · main**

![main accepts MinWidth Infinity, then no app has DevTools attached because the app crashed](https://github.com/microsoft/winappCli/blob/01404a2d6be2ebce393bb10c5f4609218c2e416d/pr-1681/f1f8a17-53023351987/r1-before-term.png?raw=true)

**After · this PR**

![The PR refuses MinWidth Infinity and get-property still shows MinWidth 0](https://github.com/microsoft/winappCli/blob/01404a2d6be2ebce393bb10c5f4609218c2e416d/pr-1681/f1f8a17-53023351987/r1-after-term.png?raw=true)

**After · this PR, in the inspector window**

![The DevTools inspector window shows the same error under MinWidth, and the app is still running](https://github.com/microsoft/winappCli/blob/01404a2d6be2ebce393bb10c5f4609218c2e416d/pr-1681/f1f8a17-53023351987/r1-after-inspector.png?raw=true)
</details>

#### What changed in the code
<sub>From the review of `f1f8a17` · same component and flow; the check now converts to float before testing for infinity</sub>
<sub>🆕 new · ✏️ changed · 🗑️ removed · no tag = unchanged</sub>

```mermaid
flowchart LR
  subgraph BEFORE["Before · main"]
    direction TB
    b_cli["winapp devtools set-property"] --> b_set["SetLiteral<br/>(in the app)"]
    b_insp["Inspector window<br/>property editor"] --> b_set
    b_set --> b_write["WriteLiteral"]
    b_write --> b_neg["NegativeDimension<br/>(Double only)"]
    b_write --> b_winui["WinUI SetProperty<br/>Infinity crashes the app"]
  end
  subgraph AFTER["After · this PR"]
    direction TB
    a_cli["winapp devtools set-property"] --> a_set["SetLiteral<br/>(in the app)"]
    a_insp["Inspector window<br/>property editor"] --> a_set
    a_set --> a_write["✏️ WriteLiteral<br/>also checks Single values"]:::chg
    a_write --> a_neg["✏️ NegativeDimension<br/>uses ParseNumber"]:::chg
    a_write --> a_inf["🆕 CrashingInfinity<br/>refuses Infinity for 5 sizes"]:::new
    a_neg --> a_parse["🆕 ParseNumber"]:::new
    a_inf --> a_parse
    a_write --> a_winui["WinUI SetProperty<br/>only reached by safe values"]
  end
  BEFORE ~~~ AFTER
  classDef new stroke:#2da44e,stroke-width:3px
  classDef chg stroke:#d4a72c,stroke-width:3px
  classDef del stroke:#cf222e,stroke-width:2px,stroke-dasharray:6 4
```

**How it works now**
- 🆕 `CrashingInfinity`: before the value reaches WinUI, refuses any value that parses as infinite (`Infinity`, `-Infinity`, `inf`, `1e999`) for `MinWidth`, `MinHeight`, `ItemWidth`, `ItemHeight` and `OpenPaneLength`. `MaxWidth`/`MaxHeight` are not on the list, so `Infinity` still works there.
- ✏️ `WriteLiteral`: checked only `Double` type names → also treats `Single` and `Windows.Foundation.Single` as numbers, so the negative-size check and the new Infinity check apply to them too.
- 🆕 `ParseNumber`: the number parsing that used to live inside `NegativeDimension`, now shared by both checks.
- ✏️ `SetLiteral`: an infinite size reached WinUI's `SetProperty` and crashed the app later → it stops before `SetProperty`. Every literal write (`set-property`, query writes, the inspector window, undo) goes through `SetLiteral`, so one check covers all of them.

<details><summary><b>How it flows</b> · 🆕 CrashingInfinity refuses the value · ✏️ SetProperty is never called · 🆕 the CLI prints an invalid-value error</summary>

**Before · main**

```mermaid
sequenceDiagram
  participant U as User
  participant CLI as winapp devtools
  participant Tap as DevTools in the app
  participant W as WinUI
  U->>CLI: set-property SubmitButton MinWidth Infinity
  CLI->>Tap: write MinWidth = Infinity (type Double)
  Tap->>Tap: WriteLiteral: not negative, so allowed
  Tap->>W: SetProperty(MinWidth, inf)
  W-->>Tap: accepted
  W->>W: next layout pass fails, app exits (0xc000027b)
  CLI-->>U: "write was accepted, but the value could not be read back"
```

**After · this PR**

```mermaid
sequenceDiagram
  participant U as User
  participant CLI as winapp devtools
  participant Tap as DevTools in the app
  participant W as WinUI
  U->>CLI: set-property SubmitButton MinWidth Infinity
  CLI->>Tap: write MinWidth = Infinity (type Double)
  Tap->>Tap: 🆕 CrashingInfinity: MinWidth + infinite value, refuse
  Note over Tap,W: ✏️ SetProperty is never called
  Tap-->>CLI: 🆕 invalid-value: must be a finite number of 0 or more
  CLI-->>U: Error: Cannot set property 'MinWidth' to 'Infinity' ... (exit 1)
```
</details>

<details><summary><b>💡 Explain it simply</b></summary>

DevTools lets you change a property of a running WinUI app, for example to see what a button looks like wider. Some sizes, such as a minimum width, can't be infinite: WinUI accepts the value, but the app crashes the next time it lays out the window. Before this PR, typing `Infinity` for one of those sizes closed your app. Now DevTools checks the value first, refuses it, and tells you that the size must be a finite number of 0 or more, so the app keeps running. Sizes where infinity is valid, such as a maximum width, still accept it.
</details>

#### Before → after · recorded live
<sub>PR build, portable exe, on `016fc0b`: `1e39` is refused and the app keeps running, `300` still applies, and `3e38` still crashes the app (the minor finding)</sub>

**After · this PR · portable exe**

[![After · this PR · portable exe: PR build portable exe on the unpackaged sample app: set-property TextInput MinWidth 1e39 (refused, app still running), 1e39 --type Single (refused), MinWidth 300 (applied), then MinWidth 3e38 (app exits: minor finding)](https://github.com/microsoft/winappCli/blob/e6be89b96dd4eb81093c92a323aab5cdd93ad441/pr-1681/016fc0b-53040507330/r1-after.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/e6be89b96dd4eb81093c92a323aab5cdd93ad441/pr-1681/016fc0b-53040507330/r1-after.mp4?raw=true)
<sub>▶ [Full recording (MP4, 30 s)](https://github.com/microsoft/winappCli/blob/e6be89b96dd4eb81093c92a323aab5cdd93ad441/pr-1681/016fc0b-53040507330/r1-after.mp4?raw=true)</sub>

<details><summary>Earlier: Before → after · recorded live · `f1f8a17` (full review)</summary>

<sub>Same steps on `main` and on this PR, portable exe</sub>

**Before · main · portable exe**

[![Before · main · portable exe: Portable exe on main: set-property SubmitButton MinWidth Infinity prints 'write was accepted, but the value could not be read back'; the sample app window disappears and Get-Process reports it crashed](https://github.com/microsoft/winappCli/blob/01404a2d6be2ebce393bb10c5f4609218c2e416d/pr-1681/f1f8a17-53023351987/r1-before.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/01404a2d6be2ebce393bb10c5f4609218c2e416d/pr-1681/f1f8a17-53023351987/r1-before.mp4?raw=true)
<sub>▶ [Full recording (MP4, 20 s)](https://github.com/microsoft/winappCli/blob/01404a2d6be2ebce393bb10c5f4609218c2e416d/pr-1681/f1f8a17-53023351987/r1-before.mp4?raw=true)</sub>


**After · this PR · portable exe**

[![After · this PR · portable exe: Portable exe on the PR: the same command prints 'must be a finite number of 0 or more'; the app stays open and Get-Process lists it](https://github.com/microsoft/winappCli/blob/01404a2d6be2ebce393bb10c5f4609218c2e416d/pr-1681/f1f8a17-53023351987/r1-after.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/01404a2d6be2ebce393bb10c5f4609218c2e416d/pr-1681/f1f8a17-53023351987/r1-after.mp4?raw=true)
<sub>▶ [Full recording (MP4, 20 s)](https://github.com/microsoft/winappCli/blob/01404a2d6be2ebce393bb10c5f4609218c2e416d/pr-1681/f1f8a17-53023351987/r1-after.mp4?raw=true)</sub>


<details><summary>Same steps with the MSIX install</summary>

**Before · main · MSIX install**

[![Before · main · MSIX install: MSIX winapp alias on main: same steps; the app crashes](https://github.com/microsoft/winappCli/blob/01404a2d6be2ebce393bb10c5f4609218c2e416d/pr-1681/f1f8a17-53023351987/r1-before-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/01404a2d6be2ebce393bb10c5f4609218c2e416d/pr-1681/f1f8a17-53023351987/r1-before-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 22 s)](https://github.com/microsoft/winappCli/blob/01404a2d6be2ebce393bb10c5f4609218c2e416d/pr-1681/f1f8a17-53023351987/r1-before-msix.mp4?raw=true)</sub>


**After · this PR · MSIX install**

[![After · this PR · MSIX install: MSIX winapp alias on the PR: same steps; the value is refused and the app keeps running](https://github.com/microsoft/winappCli/blob/01404a2d6be2ebce393bb10c5f4609218c2e416d/pr-1681/f1f8a17-53023351987/r1-after-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/01404a2d6be2ebce393bb10c5f4609218c2e416d/pr-1681/f1f8a17-53023351987/r1-after-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 20 s)](https://github.com/microsoft/winappCli/blob/01404a2d6be2ebce393bb10c5f4609218c2e416d/pr-1681/f1f8a17-53023351987/r1-after-msix.mp4?raw=true)</sub>

</details>
</details>

#### Tested live (things CI doesn't check)
| | Portable exe | MSIX install |
|---|---|---|
| `MinWidth 1e39` is refused with "must be a finite number of 0 or more", exit 1, and the app keeps running | ✅ | – |
| `MinWidth 1e39 --type Single` is refused the same way | ✅ | – |
| `MinWidth 300` still applies (`64 -> 300`) | ✅ | – |
| `MinWidth 3e38` on a `TextBox` gets through the check, then crashes the app (`0xc000027b`, same as `main`) | ❌ (minor, not from this PR) | – |

<details><summary>Earlier: Tested live (things CI doesn't check) · `f1f8a17` (full review)</summary>

| | Portable exe | MSIX install |
|---|---|---|
| main: `set-property <control> MinWidth Infinity` crashes the sample app | ✅ | ✅ |
| PR: same command refuses the value, exit 1, and the app keeps running | ✅ | ✅ |
| PR: `MinHeight Infinity`, `MinWidth 1e999`, `' +INF '`, `inf --type Single` are refused the same way | ✅ | – |
| PR: ordinary values still work (`MinWidth 300`, `MinWidth 120`) | ✅ | – |
| PR: `MinWidth -Infinity` gets the existing "nonnegative" message | ✅ | – |
| PR: `--json` returns `ok:false` with `token: invalid-value` | ✅ | – |
| PR: `MaxWidth Infinity` still applies and the app keeps running (the CLI says "could not be confirmed" on main too) | ✅ | – |
| PR: typing `Infinity` into MinWidth in the inspector window shows the error and the app keeps running | ✅ | – |
</details>
