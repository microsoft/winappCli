<!-- winapp-reviewer v1 -->
### 🤖 AI review · ✅ No blocking findings
**Next →** A maintainer can approve.

<sub>Reviewed `a55e48c` · re-checked the changes since `a55e48c` · AI-generated, maintainers decide</sub>

This PR fixes the hint `winapp pack` prints when the signing certificate's publisher doesn't match the manifest: for a `devcert.pfx`, the suggested `winapp cert generate` command now adds `--output "<devcert.pfx>" --if-exists overwrite` (and `--password <your password>` for a custom password), so running it works instead of failing with "Certificate file already exists". It was tested live on `a55e48c` with the portable exe and the MSIX install, on `main` and on this PR; one minor finding is open.

<details><summary>Since the last review (<code>a55e48c</code> → <code>a55e48c</code>)</summary>

No new commits. The last review of this commit was code-only; this run adds the live before → after test below.

| Earlier finding | Status |
|---|---|
| Empty-password certificate gets a `--password <your password>` hint that can't be followed | Still open: the hint code is unchanged ([`CertificateService.cs:748`](https://github.com/microsoft/winappCli/blob/a55e48cdbb3aa858b143f9d96802788be2520188/src/winapp-CLI/WinApp.Cli/Services/CertificateService.cs#L748)) |
</details>

#### Findings
<sub>Maintainers: tick 👍 / 👎 / 😕 under a finding to rate it. Ratings help tune the reviewer.</sub>

None blocking ✅

<details><summary>⚪ 1 minor finding</summary>

- A certificate with no password gets a `--password <your password>` hint that can't be followed. In project mode, a `.csproj` with `PackageCertificateKeyFile` and no `PackageCertificatePassword` passes an empty password. `cert generate` rejects `--password ""`, and choosing any other password leaves the project unable to open the new file. The hint on `main` failed for this setup too, and winapp never creates a PFX without a password, so this needs an uncommon setup. Optional: when the password is empty, suggest setting `PackageCertificatePassword` or updating the manifest publisher instead ([`CertificateService.cs:748`](https://github.com/microsoft/winappCli/blob/a55e48cdbb3aa858b143f9d96802788be2520188/src/winapp-CLI/WinApp.Cli/Services/CertificateService.cs#L748)). <!-- finding F3 -->
  - [ ] 👍 useful <!-- wr-rate 3 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 3 down -->
  - [ ] 😕 unsure <!-- wr-rate 3 unsure -->
</details>

#### What changed, for the user
![winapp pack's publisher-mismatch hint now gives a command that replaces devcert.pfx, so packing works afterwards](https://github.com/microsoft/winappCli/blob/c3d74c1202ee8f594adb0d753aa6a0599193929c/pr-1465/a55e48c-52808530133/r1-whatchanged.png?raw=true)

<details><summary>Plain before / after screenshots</summary>

**Before · main**

![main: the suggested cert generate fails because devcert.pfx exists, and pack still fails](https://github.com/microsoft/winappCli/blob/c3d74c1202ee8f594adb0d753aa6a0599193929c/pr-1465/a55e48c-52808530133/r1-before-term.png?raw=true)

**After · this PR**

![PR: the suggested cert generate replaces devcert.pfx, and pack signs the package](https://github.com/microsoft/winappCli/blob/c3d74c1202ee8f594adb0d753aa6a0599193929c/pr-1465/a55e48c-52808530133/r1-after-term.png?raw=true)
</details>

#### What changed in the code
<sub>From the review of `6aa8549` · No new commits; the components and flow are unchanged.</sub>
<sub>🆕 new · ✏️ changed · 🗑️ removed · no tag = unchanged</sub>

```mermaid
flowchart LR
  subgraph BEFORE["Before · main"]
    direction TB
    b_pack["winapp pack --cert devcert.pfx"] --> b_val["CertificateService<br/>publisher check"]
    b_val --> b_msg["Mismatch hint<br/>cert generate --manifest"]
    b_msg --> b_gen["winapp cert generate"]
    b_gen --> b_err["'already exists' error<br/>different path or remove file"]
  end
  subgraph AFTER["After · this PR"]
    direction TB
    a_pack["winapp pack --cert devcert.pfx"] --> a_val["CertificateService<br/>publisher check"]
    a_val --> a_msg["✏️ Mismatch hint<br/>+ --output devcert.pfx --if-exists overwrite<br/>(only for devcert.pfx)"]:::chg
    a_msg --> a_gen["winapp cert generate"]
    a_gen --> a_pfx["devcert.pfx replaced"]
    a_gen -.-> a_err["✏️ 'already exists' error<br/>also names --if-exists overwrite"]:::chg
  end
  BEFORE ~~~ AFTER
  classDef new stroke:#2da44e,stroke-width:3px
  classDef chg stroke:#d4a72c,stroke-width:3px
  classDef del stroke:#cf222e,stroke-width:2px,stroke-dasharray:6 4
```

<details><summary><b>How it flows</b> · ✏️ the mismatch hint adds --output and --if-exists overwrite for devcert.pfx · ✏️ running it replaces the file · ✏️ the next pack signs</summary>

**Before · main**

```mermaid
sequenceDiagram
  actor U as User
  participant P as winapp pack
  participant C as CertificateService
  participant G as winapp cert generate
  U->>P: pack app --cert devcert.pfx
  P->>C: check publisher (CN=Fabrikam vs CN=Contoso)
  C-->>U: mismatch: run cert generate --manifest "..."
  U->>G: cert generate --manifest "..."
  G-->>U: Certificate file already exists
  U->>P: pack app --cert devcert.pfx
  P-->>U: same mismatch error
```

**After · this PR**

```mermaid
sequenceDiagram
  actor U as User
  participant P as winapp pack
  participant C as CertificateService
  participant G as winapp cert generate
  U->>P: pack app --cert devcert.pfx
  P->>C: check publisher (CN=Fabrikam vs CN=Contoso)
  C-->>U: ✏️ mismatch: run cert generate --manifest "..." --output "...\devcert.pfx" --if-exists overwrite
  U->>G: ✏️ the suggested command
  G-->>U: ✏️ overwrites devcert.pfx (CN=Contoso, default password)
  U->>P: pack app --cert devcert.pfx
  P-->>U: ✏️ package signed
```
</details>

<details><summary><b>💡 Explain it simply</b></summary>

To sign a package, the certificate's publisher name has to match the one in the app's manifest. When they don't match, `winapp pack` tells you how to make a new certificate. On `main`, that suggested command fails right away, because `devcert.pfx` (the default certificate file) is already there, so you're stuck. This PR adds `--output <that file> --if-exists overwrite` to the suggestion when the certificate is `devcert.pfx`, so copying the command replaces the old certificate and the next `pack` works. It only does this for `devcert.pfx`, so it never suggests overwriting a certificate with any other name.
</details>

#### Before → after · recorded live
<sub>Same steps on `main` and on this PR, portable exe: `winapp pack app --cert devcert.pfx`, then the command the hint suggests, then `winapp pack` again</sub>

**Before · main · portable exe**

[![Before · main · portable exe: main portable exe: winapp pack fails with the mismatch hint; the suggested 'cert generate --manifest' fails with 'Certificate file already exists'; pack fails again](https://github.com/microsoft/winappCli/blob/c3d74c1202ee8f594adb0d753aa6a0599193929c/pr-1465/a55e48c-52808530133/r1-before.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/c3d74c1202ee8f594adb0d753aa6a0599193929c/pr-1465/a55e48c-52808530133/r1-before.mp4?raw=true)
<sub>▶ [Full recording (MP4, 38 s)](https://github.com/microsoft/winappCli/blob/c3d74c1202ee8f594adb0d753aa6a0599193929c/pr-1465/a55e48c-52808530133/r1-before.mp4?raw=true)</sub>


**After · this PR · portable exe**

[![After · this PR · portable exe: PR portable exe: the hint adds --output devcert.pfx --if-exists overwrite; running it replaces devcert.pfx; pack signs the package](https://github.com/microsoft/winappCli/blob/c3d74c1202ee8f594adb0d753aa6a0599193929c/pr-1465/a55e48c-52808530133/r1-after.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/c3d74c1202ee8f594adb0d753aa6a0599193929c/pr-1465/a55e48c-52808530133/r1-after.mp4?raw=true)
<sub>▶ [Full recording (MP4, 42 s)](https://github.com/microsoft/winappCli/blob/c3d74c1202ee8f594adb0d753aa6a0599193929c/pr-1465/a55e48c-52808530133/r1-after.mp4?raw=true)</sub>


<details><summary>Same steps with the MSIX install</summary>

**Before · main · MSIX install**

[![Before · main · MSIX install: main MSIX alias, same steps; the recorder captured only the final terminal state (all three commands' output visible: suggestion fails, pack fails again)](https://github.com/microsoft/winappCli/blob/c3d74c1202ee8f594adb0d753aa6a0599193929c/pr-1465/a55e48c-52808530133/r1-before-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/c3d74c1202ee8f594adb0d753aa6a0599193929c/pr-1465/a55e48c-52808530133/r1-before-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 7 s)](https://github.com/microsoft/winappCli/blob/c3d74c1202ee8f594adb0d753aa6a0599193929c/pr-1465/a55e48c-52808530133/r1-before-msix.mp4?raw=true)</sub>


**After · this PR · MSIX install**

[![After · this PR · MSIX install: PR MSIX alias, same steps: suggestion replaces devcert.pfx and pack signs the package](https://github.com/microsoft/winappCli/blob/c3d74c1202ee8f594adb0d753aa6a0599193929c/pr-1465/a55e48c-52808530133/r1-after-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/c3d74c1202ee8f594adb0d753aa6a0599193929c/pr-1465/a55e48c-52808530133/r1-after-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 42 s)](https://github.com/microsoft/winappCli/blob/c3d74c1202ee8f594adb0d753aa6a0599193929c/pr-1465/a55e48c-52808530133/r1-after-msix.mp4?raw=true)</sub>

</details>

<details><summary>Earlier: Before → after · recorded live · `6aa8549` (full review)</summary>

<sub>Same steps on `main` and on this PR, portable exe</sub>

**Before · main · portable exe**

[![Before · main · portable exe: pack mismatch - run main's printed hint (cert generate --manifest) - 'Certificate file already exists' - pack fails again](https://github.com/microsoft/winappCli/blob/4f32f75db633508f2032043bf331f8170d2f5f58/pr-1465/6aa8549-52408414668/r2-before.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/4f32f75db633508f2032043bf331f8170d2f5f58/pr-1465/6aa8549-52408414668/r2-before.mp4?raw=true)
<sub>▶ [Full recording (MP4, 36 s)](https://github.com/microsoft/winappCli/blob/4f32f75db633508f2032043bf331f8170d2f5f58/pr-1465/6aa8549-52408414668/r2-before.mp4?raw=true)</sub>


**After · this PR · portable exe**

[![After · this PR · portable exe: pack mismatch - run the PR's printed hint (adds --output devcert.pfx --if-exists overwrite) - file overwritten - pack signs the package](https://github.com/microsoft/winappCli/blob/4f32f75db633508f2032043bf331f8170d2f5f58/pr-1465/6aa8549-52408414668/r2-after.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/4f32f75db633508f2032043bf331f8170d2f5f58/pr-1465/6aa8549-52408414668/r2-after.mp4?raw=true)
<sub>▶ [Full recording (MP4, 36 s)](https://github.com/microsoft/winappCli/blob/4f32f75db633508f2032043bf331f8170d2f5f58/pr-1465/6aa8549-52408414668/r2-after.mp4?raw=true)</sub>


<details><summary>Same steps with the MSIX install</summary>

**Before · main · MSIX install**

[![Before · main · MSIX install: Same steps as before.mp4 through the MSIX winapp alias (main 0.10.0.8)](https://github.com/microsoft/winappCli/blob/4f32f75db633508f2032043bf331f8170d2f5f58/pr-1465/6aa8549-52408414668/r2-before-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/4f32f75db633508f2032043bf331f8170d2f5f58/pr-1465/6aa8549-52408414668/r2-before-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 35 s)](https://github.com/microsoft/winappCli/blob/4f32f75db633508f2032043bf331f8170d2f5f58/pr-1465/6aa8549-52408414668/r2-before-msix.mp4?raw=true)</sub>


**After · this PR · MSIX install**

[![After · this PR · MSIX install: Same steps as after.mp4 through the MSIX winapp alias (PR 0.8.1.96)](https://github.com/microsoft/winappCli/blob/4f32f75db633508f2032043bf331f8170d2f5f58/pr-1465/6aa8549-52408414668/r2-after-msix.preview.webp?raw=true)](https://github.com/microsoft/winappCli/blob/4f32f75db633508f2032043bf331f8170d2f5f58/pr-1465/6aa8549-52408414668/r2-after-msix.mp4?raw=true)
<sub>▶ [Full recording (MP4, 36 s)](https://github.com/microsoft/winappCli/blob/4f32f75db633508f2032043bf331f8170d2f5f58/pr-1465/6aa8549-52408414668/r2-after-msix.mp4?raw=true)</sub>

</details>
</details>

#### Tested live (things CI doesn't check)
| | Portable exe | MSIX install |
|---|---|---|
| `pack` with a CN=Fabrikam `devcert.pfx` and a CN=Contoso manifest: hint adds `--output "<devcert.pfx>" --if-exists overwrite` | ✅ | ✅ |
| Running the suggested command replaces `devcert.pfx` (on `main` it fails: "Certificate file already exists") | ✅ | ✅ |
| `pack` again afterwards signs the package (on `main` it still fails) | ✅ | ✅ |
| Custom-password certificate: hint adds `--password <your password>` and doesn't print the password | ✅ | – |
| `cert generate` "already exists" error now mentions `--if-exists overwrite` | ✅ | – |

<details><summary>Earlier: Tested live (things CI doesn't check) · `6aa8549` (full review)</summary>

| | Portable exe | MSIX install |
|---|---|---|
| Publisher mismatch on `devcert.pfx`: hint adds `--output` and `--if-exists overwrite` | ✅ | ✅ |
| Running the printed hint replaces `devcert.pfx`, and the next `pack` signs the package (main: still fails) | ✅ | ✅ |
| `cert generate` on an existing file names `--if-exists overwrite` in its error | ✅ | – |
| `--json` "already exists" error output unchanged | ✅ | – |
| A certificate with another name (`mycert.pfx`, `other.pfx`) gets no overwrite suggestion | ✅ | – |
| Certificate given as `..\devcert.pfx` → suggestion uses its full path | ✅ | – |
| With a custom `--cert-password`, following the hint keeps `pack` working | ❌ | – |
</details>
