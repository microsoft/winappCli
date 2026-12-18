# Migrate a UWP app to WinUI 3

```powershell
winapp migrate uwp create ".\LegacyApp" --output ".\DesktopApp"
winapp migrate uwp todo status ".\DesktopApp"
```

This workflow creates a separate WinUI 3 project from a C# Universal Windows Platform (UWP) application. It preserves the source and lists work that needs source-aware implementation. It does not claim that mechanical conversion, a successful build or a launched window proves equivalent behavior. C++/WinRT, Visual Basic and manifest-only inputs are not supported.

## Create the target

Use the directory containing exactly one top-level C# UWP `.csproj`, not the solution or repository root. The source does not need to build or launch. Choose a new output directory; an existing output may contain only `.git` or `.github` metadata.

You need the .NET SDK. Migration uses the current executable's `winapp new` workflow to install or reuse the official WinUI template pack without interactive prompts. Use `winapp new --list` to check the available templates. The generated WinUI project also needs the SDK and Windows App SDK packages required by its template.

```powershell
winapp migrate uwp create ".\LegacyApp" --output ".\DesktopApp" --name DesktopApp
```

`--name` defaults to the source project name with an `App` suffix. `--package-identity <guid>` replaces the generated package identity. `--portable-report` records the target root as `.` so the target can be moved.

Project references are followed within the nearest source Git workspace, or within the entry directory when there is no Git root. Use `--source-workspace` to explicitly include intended siblings:

```powershell
winapp migrate uwp create ".\LegacyApp" --output ".\DesktopApp" --source-workspace "."
```

The tool does not scan every workspace project or execute source MSBuild imports. Supported libraries get separate projects under `.migration-projects`. Supported explicit shared-file references get project-owned copies under `.migration-files`. Conditions and reference metadata are retained, not treated as instructions to activate every branch. Review unresolved dependencies, custom build logic and uncertain resource ownership in the generated TODOs.

## Implement the TODOs

```powershell
winapp migrate uwp todo status ".\DesktopApp"
winapp migrate uwp todo show ".\DesktopApp" UWMIG003
```

Follow each item's `showCommand` to read its source facts, repair guidance and remaining obligations. TODO output uses bounded JSON pages. Follow `nextCommand` until `hasMore` is false; the first page is not the complete guidance. If a cursor becomes stale after changes, restart the read without `--cursor`.

Implement source behavior before building the target. Record only work actually completed:

```powershell
winapp migrate uwp todo record ".\DesktopApp" UWMIG003 --outcome implemented --summary "Replaced the source dependency; not yet build/runtime verified." --evidence ".\Services\Replacement.cs"
```

The first development build or launch is blocked until every current TODO has a recorded implementation. `pendingFirstPass: 0` means that ordering requirement is satisfied, not that the app is correct. Use `todo discover --help` when source review finds a genuinely new migration obligation.

The `uwp-to-winapp` agent skill follows the same workflow. Its Copilot hook applies only to recognized UWP migration workspaces or an already-active migration session. Ordinary winapp work outside those sessions is unchanged.

## Build and debug

```powershell
winapp migrate uwp dev build ".\DesktopApp"
winapp migrate uwp dev run ".\DesktopApp"
winapp migrate uwp dev ui ".\DesktopApp" -- list-windows --json
```

Development commands use the current `winapp.exe` by default, so another version on PATH is not selected. An explicit `--winapp <path>` takes precedence, followed by `WINAPP_MIGRATE_WINAPP_PATH`. Build/run support `--configuration`, `--architecture`, `--runtime`, `--framework` and repeatable `--property Name=Value`.

Development output is a diagnostic JSON index. Follow `ResultPath` for the full result and `OutputPath`/`ErrorPath` for the underlying output. `--raw-output` prints the saved streams unchanged. Use `dev run --debug-output` for runtime diagnostics. After the first permitted build/run attempt begins, iterative repair and development remain available even if it fails.

Refresh mechanically owned evidence after changing project items:

```powershell
winapp migrate uwp verify ".\DesktopApp"
```

`verify` does not build the app. Use its configuration, architecture, runtime, framework and property options to select a context, and read the reported evaluation scope. `decide-project-item --help` describes explicit coverage or constrained-exclusion decisions for report-declared project items.

Finish by reviewing source behavior and reporting actual build/launch results, remaining TODOs and behavior that has not been exercised. The tool does not perform automated source/target UI comparison or application-equivalence acceptance.

## Source

The migration implementation and knowledge were brought from [winapp-migrate](https://github.com/qiutongMS/winapp-migrate), under the MIT license. Its Microsoft Corporation and Contributors copyright notices are retained.
