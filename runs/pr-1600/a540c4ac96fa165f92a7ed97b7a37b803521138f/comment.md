<!-- winapp-reviewer v1 -->
### 🤖 AI review · ✅ No blocking findings
**Next →** A maintainer can approve. @Arslan-TR nothing required.

<sub>Reviewed `a540c4a` · tested with CI run 52377545495 · AI-generated, maintainers decide</sub>

#### Findings
None blocking ✅

#### What changed, for the user
![winapp package now puts contrast-black/white icons and the file-type icon into resources.pri](https://github.com/microsoft/winappCli/blob/ea4ae400e9e5245eb22692f51b0eb5369799ba4e/pr-1600/a540c4a-52646699463/r1-whatchanged.png?raw=true)

<details><summary>Plain before / after screenshots</summary>

**Before · main**

![main build: resources.pri lists 4 icon candidates, no contrast or file-type icons](https://github.com/microsoft/winappCli/blob/ea4ae400e9e5245eb22692f51b0eb5369799ba4e/pr-1600/a540c4a-52646699463/r1-before-term.png?raw=true)

**After · this PR**

![PR build: resources.pri also lists the contrast-white, contrast-black and FileIcon candidates](https://github.com/microsoft/winappCli/blob/ea4ae400e9e5245eb22692f51b0eb5369799ba4e/pr-1600/a540c4a-52646699463/r1-after-term.png?raw=true)
</details>

#### What changed in the code
<sub>🆕 new · ✏️ changed · 🗑️ removed · no tag = unchanged</sub>

```mermaid
flowchart LR
  subgraph BEFORE["Before · main"]
    direction TB
    b_cmd["winapp package / run"] --> b_list["Icon list<br/>(MrtAssetHelper)"]
    b_list --> b_app["App icon reader<br/>(manifest logos)"]
    b_list --> b_quals["Variant matcher<br/>contrast-standard, -high only"]
    b_list --> b_pri["resources.pri"]
    b_list --> b_copy["Asset copy into package"]
    b_upd["winapp manifest update-assets"] --> b_app
  end
  subgraph AFTER["After · this PR"]
    direction TB
    a_cmd["winapp package / run"] --> a_list["✏️ Icon list<br/>adds file-type icons"]
    a_list --> a_app["App icon reader<br/>(manifest logos)"]
    a_list --> a_ft["🆕 File-type icon reader<br/>uap:Logo of FileTypeAssociation"]:::new
    a_list --> a_quals["✏️ Variant matcher<br/>also contrast-black, -white"]:::chg
    a_list --> a_pri["resources.pri"]
    a_list --> a_copy["Asset copy into package"]
    a_upd["winapp manifest update-assets"] --> a_app
  end
  BEFORE ~~~ AFTER
  class a_list chg
  classDef new stroke:#2da44e,stroke-width:3px
  classDef chg stroke:#d4a72c,stroke-width:3px
  classDef del stroke:#cf222e,stroke-width:2px,stroke-dasharray:6 4
```

<details><summary><b>How it flows</b> · 🆕 file-type icons are read from the manifest · ✏️ contrast-black/white count as icon variants · ✏️ both end up in resources.pri</summary>

**Before · main**

```mermaid
sequenceDiagram
  participant U as User
  participant P as winapp package
  participant L as Icon list
  participant M as appxmanifest.xml
  participant R as makepri
  U->>P: winapp package app
  P->>L: which icons go in resources.pri?
  L->>M: read app logos (Square44x44Logo, ...)
  L->>L: expand variants (scale, contrast-standard/high)
  L-->>P: AppList, MedTile, StoreLogo + variants
  P->>R: build resources.pri from that list
  R-->>U: package without contrast-black/white or file-type icons
```

**After · this PR**

```mermaid
sequenceDiagram
  participant U as User
  participant P as winapp package
  participant L as Icon list
  participant M as appxmanifest.xml
  participant R as makepri
  U->>P: winapp package app
  P->>L: which icons go in resources.pri?
  L->>M: read app logos (Square44x44Logo, ...)
  L->>M: 🆕 read file-type icons (FileTypeAssociation uap:Logo)
  L->>L: ✏️ expand variants (scale, contrast-standard/high/black/white)
  L-->>P: ✏️ also contrast-black/white and FileIcon + variants
  P->>R: build resources.pri from that list
  R-->>U: ✏️ package indexes high-contrast and file-type icons
```
</details>

<details><summary><b>💡 Explain it simply</b></summary>

`resources.pri` is the index Windows reads to choose which version of an icon to show, for example a sharper one on a high-DPI screen or a black-and-white one in a high-contrast theme. Before this PR, `winapp package` left two kinds of icons out of that index: high-contrast black and white icons (`AppList.scale-200_contrast-black.png`), and the icons of file types the app registers (the `uap:Logo` of a file type association). The files were in the package, but Windows couldn't pick them. Now winapp recognizes `contrast-black` and `contrast-white` as icon variants and also reads file-type icons from the manifest, so both are indexed. `winapp manifest update-assets` still leaves file-type icons alone.
</details>

#### Before → after · recorded live
<sub>Same steps on `main` and on this PR, portable exe</sub>

**Before · main · portable exe**

[![Before · main · portable exe: winapp package app, extract resources.pri, makepri dump, list candidates: 4 entries, no contrast or FileIcon](https://github.com/microsoft/winappCli/blob/ea4ae400e9e5245eb22692f51b0eb5369799ba4e/pr-1600/a540c4a-52646699463/r1-before.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/ea4ae400e9e5245eb22692f51b0eb5369799ba4e/pr-1600/a540c4a-52646699463/r1-before.mp4?raw=true)
<sub>▶ [Full recording (MP4, 30 s)](https://github.com/microsoft/winappCli/blob/ea4ae400e9e5245eb22692f51b0eb5369799ba4e/pr-1600/a540c4a-52646699463/r1-before.mp4?raw=true)</sub>


**After · this PR · portable exe**

[![After · this PR · portable exe: same steps: 8 entries, adds contrast-white, contrast-black, FileIcon.scale-200, FileIcon](https://github.com/microsoft/winappCli/blob/ea4ae400e9e5245eb22692f51b0eb5369799ba4e/pr-1600/a540c4a-52646699463/r1-after.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/ea4ae400e9e5245eb22692f51b0eb5369799ba4e/pr-1600/a540c4a-52646699463/r1-after.mp4?raw=true)
<sub>▶ [Full recording (MP4, 30 s)](https://github.com/microsoft/winappCli/blob/ea4ae400e9e5245eb22692f51b0eb5369799ba4e/pr-1600/a540c4a-52646699463/r1-after.mp4?raw=true)</sub>


<details><summary>Same steps with the MSIX install</summary>

**Before · main · MSIX install**

[![Before · main · MSIX install: same steps through the MSIX winapp alias: 4 entries](https://github.com/microsoft/winappCli/blob/ea4ae400e9e5245eb22692f51b0eb5369799ba4e/pr-1600/a540c4a-52646699463/r1-before-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/ea4ae400e9e5245eb22692f51b0eb5369799ba4e/pr-1600/a540c4a-52646699463/r1-before-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 30 s)](https://github.com/microsoft/winappCli/blob/ea4ae400e9e5245eb22692f51b0eb5369799ba4e/pr-1600/a540c4a-52646699463/r1-before-msix.mp4?raw=true)</sub>


**After · this PR · MSIX install**

[![After · this PR · MSIX install: same steps through the MSIX winapp alias: 8 entries including contrast and FileIcon](https://github.com/microsoft/winappCli/blob/ea4ae400e9e5245eb22692f51b0eb5369799ba4e/pr-1600/a540c4a-52646699463/r1-after-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/ea4ae400e9e5245eb22692f51b0eb5369799ba4e/pr-1600/a540c4a-52646699463/r1-after-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 30 s)](https://github.com/microsoft/winappCli/blob/ea4ae400e9e5245eb22692f51b0eb5369799ba4e/pr-1600/a540c4a-52646699463/r1-after-msix.mp4?raw=true)</sub>

</details>

#### Tested live (things CI doesn't check)
| | Portable exe | MSIX install |
|---|---|---|
| `winapp package` indexes `contrast-black` / `contrast-white` icons in `resources.pri` | ✅ | ✅ |
| `winapp package` indexes the file-type icon and its `scale-200` variant | ✅ | ✅ |
| The package contains the contrast and file-type icon files | ✅ | – |
| Manifest outside the input folder (`--manifest src\appxmanifest.xml`): contrast and file-type variants copied into the package | ✅ | – |
| `winapp manifest update-assets` leaves the file-type icon unchanged | ✅ | – |
| MSIX installs and its `winapp` alias runs the PR build | – | ✅ |
