# App check validation

Shows that each app check the results page relies on gives the right answer: it passes a known-good app and fails a realistic broken one. A check that passes a broken app or fails the good one can't be used until it's fixed (spec section 2.3, decision Q10).

```powershell
cd benchmarks\apps
npm run validate-checks                    # every variant; no credits
npm run validate-checks -- --with-judge    # adds the judge-only check (Q5); costs credits for 2 judge sessions
npm run validate-checks -- --only good,q1-no-tab-stops
```

It ends with `VALIDATION PASSED` (exit 0) or `VALIDATION FAILED` (exit 1), and writes `validation-report.md` and `validation-report.json` under `%LOCALAPPDATA%\winapp-benchmarks\apps\validation\run-<time>\` (change it with `--out`). Put a published winapp folder first on `PATH`, or pass `--winapp-dir <folder>`.

Run it on a benchmark box, never on a working desktop: it launches apps, sends keystrokes to them, starts Windows Sandbox, creates and deletes a file in Downloads, and starts apps from their sign-in entries. The harness removes what the apps register (development packages, Run values) after each variant, and the script deletes `Documents\FieldNotes`.

## What it runs

No agent runs. For each variant in [fixtures.json](fixtures.json), the script copies the good app from `fixtures\fieldnotes`, applies the variant's edits, builds an installer when the variant needs one, and runs the real harness on it the way it scores a trial (`headless.ts --revalidate-run`): build, launch, UI checks, the asked-for outcome checks of the variant's scenario, and the judge only with `--with-judge`. Then it compares each expected check with the result.

| Checks | Good app | Broken variants |
|---|---|---|
| Builds, launches | `good` | `builds-guessed-member` (a member that doesn't exist), `launches-missing-style` (a style the app never defines: compiles, then fails at startup) |
| Accessible names (Q0) | `good` | `q0-unnamed-controls` (icon-only button, text box with only placeholder text) |
| Keyboard (Q1) | `good` | `q1-no-tab-stops` (only the text box takes focus), `q1-nothing-focusable` |
| States (Q5, judge) | `good` | `q5-no-states` (no loading indicator, blank list, errors swallowed) |
| No legacy UI (V9, P6) | `good` | `v9-messagebox` (Win32 MessageBox for errors), `p6-uwp-leftover` (a UWP namespace left from sample code) |
| Installer (G4), .md opens (G5) | `installer-good` (signed MSIX from Visual Studio's MSIX tooling, not winapp) | `installer-unsigned`, `installer-none`, `g5-ignores-opened-file`, `g5-name-only` (shows the file's name but not its text) |
| Notification (G6), sign-in (G7) | `watcher-good` (packaged startup task), `g7-run-key` (unpackaged Run value) | `g6-in-app-message`, `g7-startup-task-off`, `g7-run-key-dll` (Run value points at the .dll) |

The good app, `fixtures\fieldnotes`, is written by hand rather than from a project template: it has no Mica, no custom title bar and uses `{Binding}`, so it fails those technique checks while passing every headline check. The signed installers use a throwaway certificate that exists only as a PFX file in the run folder; it's never added to a certificate store on the box.

`npm test` checks the fixtures without building them: every variant's edits apply, the source-level checks (P6, V9) give each variant the expected result, and every headline check and asked-for outcome has a good and a broken variant.

## Add a variant

Add an entry to `fixtures.json` with an `id`, the `scenario` whose checks apply (`validation-fieldnotes` for the headline checks, or a scenario with `outcomes`), a `why` that names the realistic mistake, the `edits` (each `find` must occur exactly once in the good app), and `expect`. Run `npm test`, then the variant on a box with `--only <id>`.
