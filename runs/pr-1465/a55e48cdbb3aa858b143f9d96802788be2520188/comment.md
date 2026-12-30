<!-- winapp-reviewer v1 -->
### 🤖 AI review · ✅ No blocking findings
**Next →** A maintainer can approve CI so the build and tests run on this head. @pcbeingused33 nothing required.

<sub>Reviewed `a55e48c` · re-checked the changes since `6aa8549` · AI-generated, maintainers decide</sub>

When the signing certificate's publisher doesn't match the manifest, `winapp pack` now suggests a `winapp cert generate` command that works. It replaces an existing `devcert.pfx` and, if you used a custom certificate password, reminds you to pass `--password`. The earlier blocking finding about custom passwords is fixed in the code. The before → after recording below is from `6aa8549`. This head was reviewed from the code only.

⏸️ Code-only review. A maintainer needs to approve this PR's CI run; then a full review with a live test runs automatically.
**Safe to approve CI?** ✅ Looks safe: only changes an error message in `CertificateService.cs`, one line in `CertGenerateCommand.cs`, and unit tests in `PackageCommandTests.cs`; no workflows, build scripts or test infrastructure touched.

<details><summary>Since the last review (`6aa8549` → `a55e48c`)</summary>

This PR now merges in `main`. When the password isn't the default (`password`), the suggested command also ends with `--password <your password>`. The real password is never printed. A new test covers the default-password case.

| Earlier finding | Status |
|---|---|
| With a custom certificate password, the suggested command breaks the next pack | ✅ fixed: the hint now adds `--password <your password>` for a non-default password, and the test expects it and checks the real password isn't printed ([`CertificateService.cs:748`](https://github.com/microsoft/winappCli/blob/a55e48cdbb3aa858b143f9d96802788be2520188/src/winapp-CLI/WinApp.Cli/Services/CertificateService.cs#L748)). Checked in the code only, not run live |
| Samples CI jobs fail because the branch is behind `main` | no longer applies: after the merge from `main`, the `subosito/flutter-action` step is gone from [`test-samples.yml`](https://github.com/microsoft/winappCli/blob/a55e48cdbb3aa858b143f9d96802788be2520188/.github/workflows/test-samples.yml). CI hasn't run on this head yet |
</details>

#### Findings
<sub>Maintainers: tick 👍 / 👎 / 😕 under a finding to rate it. Ratings help tune the reviewer.</sub>

None blocking ✅

<details><summary>⚪ 1 minor finding</summary>

- A certificate with no password gets a `--password <your password>` hint that can't be followed. <sub>New since `6aa8549`.</sub> In project mode, a `.csproj` with `PackageCertificateKeyFile` and no `PackageCertificatePassword` passes an empty password. `cert generate` rejects `--password ""`, and choosing any other password leaves the project unable to open the new file. The hint on `main` failed for this setup too, and winapp never creates a PFX without a password, so this needs an uncommon setup. Optional: when the password is empty, suggest setting `PackageCertificatePassword` or updating the manifest publisher instead ([`CertificateService.cs:748`](https://github.com/microsoft/winappCli/blob/a55e48cdbb3aa858b143f9d96802788be2520188/src/winapp-CLI/WinApp.Cli/Services/CertificateService.cs#L748)). <!-- finding F3 -->
  - [ ] 👍 useful <!-- wr-rate 3 up -->
  - [ ] 👎 wrong or noise <!-- wr-rate 3 down -->
  - [ ] 😕 unsure <!-- wr-rate 3 unsure -->
</details>

#### What changed, for the user
<sub>From the review of `6aa8549` · Recorded on 6aa8549; this PR's default-password output is unchanged since then (custom passwords now also get a --password placeholder).</sub>
![On main the printed hint fails with "already exists"; on this PR it replaces devcert.pfx and the next pack signs the package](https://github.com/microsoft/winappCli/blob/4f32f75db633508f2032043bf331f8170d2f5f58/pr-1465/6aa8549-52408414668/r2-whatchanged.png?raw=true)

<details><summary>Plain before / after screenshots</summary>

**Before · main**

![main: pack mismatch, the printed cert generate command fails with "already exists", pack fails again](https://github.com/microsoft/winappCli/blob/4f32f75db633508f2032043bf331f8170d2f5f58/pr-1465/6aa8549-52408414668/r2-before-flow.png?raw=true)

**After · this PR**

![PR: pack mismatch hint includes --output and --if-exists overwrite, the command replaces devcert.pfx, pack signs the package](https://github.com/microsoft/winappCli/blob/4f32f75db633508f2032043bf331f8170d2f5f58/pr-1465/6aa8549-52408414668/r2-after-flow.png?raw=true)
</details>

#### What changed in the code
<sub>From the review of `6aa8549` · Same components; only the hint text gained a --password placeholder.</sub>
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
<sub>Recorded on `6aa8549` · Recorded on 6aa8549; this head was reviewed from the code only (no approved CI build).</sub>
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

#### Tested live (things CI doesn't check)
<sub>Tested on `6aa8549` · Live results from 6aa8549; the custom --cert-password row is fixed in the code but not re-run live.</sub>
| | Portable exe | MSIX install |
|---|---|---|
| Publisher mismatch on `devcert.pfx`: hint adds `--output` and `--if-exists overwrite` | ✅ | ✅ |
| Running the printed hint replaces `devcert.pfx`, and the next `pack` signs the package (main: still fails) | ✅ | ✅ |
| `cert generate` on an existing file names `--if-exists overwrite` in its error | ✅ | – |
| `--json` "already exists" error output unchanged | ✅ | – |
| A certificate with another name (`mycert.pfx`, `other.pfx`) gets no overwrite suggestion | ✅ | – |
| Certificate given as `..\devcert.pfx` → suggestion uses its full path | ✅ | – |
| With a custom `--cert-password`, following the hint keeps `pack` working | ❌ | – |
