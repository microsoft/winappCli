<!-- winapp-reviewer v1 -->
### 🤖 AI review · ✅ No blocking findings
**Next →** A maintainer can approve. @Arslan-TR nothing required.

<sub>Reviewed `a540c4a` · tested with CI run 52377545495 · AI-generated, maintainers decide</sub>

#### Findings
None blocking ✅

#### What changed, for the user
![winapp pack now puts contrast-black/white app icons and the file-type icon into resources.pri](https://github.com/microsoft/winappCli/blob/bd29f7df24a0c1e686bd05768687796de9c27270/pr-1600/a540c4a-52650992435/r1-whatchanged.png?raw=true)

<details><summary>Plain before / after screenshots</summary>

**Before · main**

![main: AppList.png has 2 candidates and there is no FileIcon.png entry](https://github.com/microsoft/winappCli/blob/bd29f7df24a0c1e686bd05768687796de9c27270/pr-1600/a540c4a-52650992435/r1-before-term.png?raw=true)

**After · this PR**

![PR: AppList.png has 4 candidates including contrast-black and contrast-white, and FileIcon.png is indexed](https://github.com/microsoft/winappCli/blob/bd29f7df24a0c1e686bd05768687796de9c27270/pr-1600/a540c4a-52650992435/r1-after-term.png?raw=true)
</details>

#### What changed in the code
<sub>🆕 new · ✏️ changed · 🗑️ removed · no tag = unchanged</sub>

```mermaid
flowchart LR
  subgraph BEFORE["Before · main"]
    direction TB
    b_cmd["winapp pack / run<br/>debug identity"] --> b_mrt["MrtAssetHelper<br/>asset list"]
    b_mrt --> b_ext["App icon reader<br/>VisualElements, Logo"]
    b_mrt --> b_q["Qualifier check<br/>contrast-standard, high"]
    b_mrt --> b_pri["resources.pri"]
    b_ua["manifest update-assets"] --> b_ext
  end
  subgraph AFTER["After · this PR"]
    direction TB
    a_cmd["winapp pack / run<br/>debug identity"] --> a_mrt["✏️ MrtAssetHelper<br/>also lists file-type icons"]:::chg
    a_mrt --> a_ext["App icon reader<br/>VisualElements, Logo"]
    a_mrt --> a_ftl["🆕 File-type icon reader<br/>FileTypeAssociation/uap:Logo"]:::new
    a_mrt --> a_q["✏️ Qualifier check<br/>+ contrast-black, white"]:::chg
    a_mrt --> a_pri["resources.pri"]
    a_ua["manifest update-assets"] --> a_ext
  end
  BEFORE ~~~ AFTER
  classDef new stroke:#2da44e,stroke-width:3px
  classDef chg stroke:#d4a72c,stroke-width:3px
  classDef del stroke:#cf222e,stroke-width:2px,stroke-dasharray:6 4
```

<details><summary><b>How it flows</b> · 🆕 file-type icons (uap:Logo) join the icon list · ✏️ contrast-black/white variants are found · ✏️ resources.pri indexes both</summary>

**Before · main**

```mermaid
sequenceDiagram
  participant U as User
  participant P as winapp pack
  participant M as MrtAssetHelper
  participant F as Assets folder
  participant R as makepri
  U->>P: winapp pack .\app
  P->>M: list manifest icons
  M->>F: find variants of app icons
  F-->>M: scale variants only (contrast-black/white skipped)
  M-->>P: app icons (no file-type icon)
  P->>R: index listed files
  R-->>U: resources.pri without contrast or file-type icons
```

**After · this PR**

```mermaid
sequenceDiagram
  participant U as User
  participant P as winapp pack
  participant M as MrtAssetHelper
  participant F as Assets folder
  participant R as makepri
  U->>P: winapp pack .\app
  P->>M: list manifest icons
  M->>M: 🆕 add file-type icons (uap:Logo)
  M->>F: find variants of every icon
  F-->>M: ✏️ scale and contrast-black/white variants
  P->>R: index listed files
  R-->>U: ✏️ resources.pri with contrast and file-type icons
```
</details>

<details><summary><b>💡 Explain it simply</b></summary>

Windows picks an app's icon from `resources.pri`, an index of every image variant in the package (sizes, themes, high contrast). Before this PR, winapp left two kinds of icons out of that index: icons made for the black and white high-contrast themes (`...contrast-black.png`, `...contrast-white.png`), and the icon shown for files your app opens (the `uap:Logo` of a file type association). Now winapp recognizes both, so Windows can use them. `winapp manifest update-assets` still leaves your file-type icon alone.
</details>

#### Before → after · recorded live
<sub>Same steps on `main` and on this PR, portable exe</sub>

**Before · main · portable exe**

[![Before · main · portable exe: winapp pack .\app --no-sign, then resources.pri summary: AppList.png 2 candidates, no FileIcon.png](https://github.com/microsoft/winappCli/blob/bd29f7df24a0c1e686bd05768687796de9c27270/pr-1600/a540c4a-52650992435/r1-before.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/bd29f7df24a0c1e686bd05768687796de9c27270/pr-1600/a540c4a-52650992435/r1-before.mp4?raw=true)
<sub>▶ [Full recording (MP4, 30 s)](https://github.com/microsoft/winappCli/blob/bd29f7df24a0c1e686bd05768687796de9c27270/pr-1600/a540c4a-52650992435/r1-before.mp4?raw=true)</sub>


**After · this PR · portable exe**

[![After · this PR · portable exe: Same steps: AppList.png 4 candidates incl. contrast-WHITE/BLACK, FileIcon.png 2 candidates](https://github.com/microsoft/winappCli/blob/bd29f7df24a0c1e686bd05768687796de9c27270/pr-1600/a540c4a-52650992435/r1-after.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/bd29f7df24a0c1e686bd05768687796de9c27270/pr-1600/a540c4a-52650992435/r1-after.mp4?raw=true)
<sub>▶ [Full recording (MP4, 35 s)](https://github.com/microsoft/winappCli/blob/bd29f7df24a0c1e686bd05768687796de9c27270/pr-1600/a540c4a-52650992435/r1-after.mp4?raw=true)</sub>


<details><summary>Same steps with the MSIX install</summary>

**Before · main · MSIX install**

[![Before · main · MSIX install: Same steps through the MSIX winapp alias on main](https://github.com/microsoft/winappCli/blob/bd29f7df24a0c1e686bd05768687796de9c27270/pr-1600/a540c4a-52650992435/r1-before-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/bd29f7df24a0c1e686bd05768687796de9c27270/pr-1600/a540c4a-52650992435/r1-before-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 37 s)](https://github.com/microsoft/winappCli/blob/bd29f7df24a0c1e686bd05768687796de9c27270/pr-1600/a540c4a-52650992435/r1-before-msix.mp4?raw=true)</sub>


**After · this PR · MSIX install**

[![After · this PR · MSIX install: Same steps through the MSIX winapp alias on the PR build](https://github.com/microsoft/winappCli/blob/bd29f7df24a0c1e686bd05768687796de9c27270/pr-1600/a540c4a-52650992435/r1-after-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/bd29f7df24a0c1e686bd05768687796de9c27270/pr-1600/a540c4a-52650992435/r1-after-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 35 s)](https://github.com/microsoft/winappCli/blob/bd29f7df24a0c1e686bd05768687796de9c27270/pr-1600/a540c4a-52650992435/r1-after-msix.mp4?raw=true)</sub>

</details>

#### Tested live (things CI doesn't check)
| | Portable exe | MSIX install |
|---|---|---|
| `winapp pack` indexes contrast-black / contrast-white app icon variants | ✅ | ✅ |
| `winapp pack` indexes the file-type icon and its scale-200 variant | ✅ | ✅ |
| Manifest in another folder (`--manifest`): contrast and file-type icon variants are copied into the package and indexed | ✅ | – |
| File-type icon with a dot in its name (`Note.Doc.png`) keeps its scale-200 variant | ✅ | – |
| `winapp manifest update-assets` leaves the file-type icon unchanged | ✅ | – |
| `winapp run --no-launch` indexes the file-type icon in the loose layout | ✅ | – |
