# Windows App Development CLI v0.9.0: Search WinUI Samples and Docs with `winapp ask`, Record Audio, Reactor DevTools, and More

![WinApp CLI v0.9.0 release hero image](images/header.png)

Windows App Development CLI v0.9.0 is out today. Here are the highlights:

- **`winapp ask`**: search WinUI samples and Microsoft Learn documentation together from one command.
- **Audio and unclipped menu recording**: record app, system, or Windows Sandbox audio with `winapp ui record --audio`, and capture menus past the window edge with `--padding` and `--background`.
- **`Microsoft.UI.Reactor` in DevTools and `winapp perf`**: inspect Reactor components with C# source locations, edit component state, and spot wasted renders.
- **Live resource and binding edits in DevTools**: assign `{ThemeResource}` and `{StaticResource}` keys from `winapp devtools set-property`, and install or write back bindings over the protocol.
- **Cleaner CI packaging**: override an MSIX version per run with `winapp package --version` and control existing certificates with `--generate-cert --if-exists`.
- **Performance timelines and non-admin Store app capture**: view window response-delay timelines in `winapp perf analyze` and record AppContainer apps with `winapp perf start` without administrator rights.

Install or update with `winget install Microsoft.WinAppCLI`, or visit [the GitHub repository](https://github.com/microsoft/winappCli) for npm and other options.

Here's a tour of what's new.

## Search WinUI samples and Microsoft Learn with `winapp ask`

Looking up a Windows feature often means bouncing between WinUI Gallery samples and Microsoft Learn documentation. `winapp ask` searches both in one command: it returns matching local sample IDs first, followed by up to three Microsoft Learn links with short plain-text excerpts.

```powershell
winapp ask "how do I add a jump list?"
```

<!-- Screenshot placeholder: `winapp ask "how do I add a jump list?"` terminal output showing sample matches and Microsoft Learn excerpts -->

`winapp ask` returns search results rather than a generated answer. Keep queries short and focused on one feature for fast results. `winapp find-ui` stays separate for offline, sample-only lookups; `winapp ask` sends your query to the public Microsoft Learn search service, so do not include secrets or private project text. If Learn is offline or times out, local sample results still appear alongside the error details. See the [CLI usage reference](https://github.com/microsoft/winappCli/blob/main/docs/usage.md) for options including `--json`.

## Record app or Sandbox audio and unclipped menus with `winapp ui record`

Until now, `winapp ui record` captured silent video and clipped any `MenuFlyout` or popup that opened past the window edge. In v0.9.0, you can record synchronized AAC audio into the same MP4 and keep overflowing menus in frame.

```powershell
# Record app audio and add a 40 px framed border
winapp ui record -a calculator --audio app --padding 40 --background "#1e1e1e" -o demo.mp4

# Record Windows Sandbox audio (including Narrator) for accessibility checks
winapp ui record -a MyApp --on sandbox --audio --duration-sec 15 -o narrator-test.mp4
```

<!-- Screenshot placeholder: `winapp ui record` demo video showing an open MenuFlyout recorded past the window edge with audio -->

Pass `--audio` (or `--audio app`) to record only the target app and its child processes, `--audio system` for full machine audio including Narrator, or `--audio` with `--on sandbox` (or `winapp target record --audio`) to capture everything the Sandbox plays without picking up your host PC. If audio cannot be recorded, the command fails with `audio_unavailable` instead of writing a silent video.

By default (`--padding auto`), recordings keep one steady frame size and expand to include menus that reach up to 400 px past the window edge. Pass `--padding <px>` with `--background` (`#RRGGBB`, `black`, `white`, `green`, `blue`, or `magenta`) for framed demos or chroma-keying, or `--padding 0` for the window alone. Sandbox recordings default to `--padding 0`; pass `--padding auto` with `--duration-sec` when you need menus past the edge. See the [UI Automation guide](https://github.com/microsoft/winappCli/blob/main/docs/ui-automation.md) for details.

## Inspect and profile `Microsoft.UI.Reactor` apps

WinUI DevTools and `winapp perf` now understand `Microsoft.UI.Reactor` (experimental), the pure-C# component framework for WinUI. Because Reactor apps have no XAML, DevTools previously showed only raw controls with no source links.

```powershell
# Inspect Reactor components alongside the WinUI controls they render
winapp devtools inspect -a MyReactorApp
```

<!-- Screenshot placeholder: `winapp devtools inspect` and the DevTools inspector showing Reactor component hierarchy, C# source lines, and component state -->

`inspect`, `search`, and `live` now show Reactor components next to their rendered controls with the C# file and line that created each one, and selectors such as `<Counter>/Button`, `key=t1`, and `App.cs:35` work across commands. New DevTools commands (`get-state`, `set-state`, `rerender`, `invoke-handler`, `get-resource`, `set-resource`, and `logs`) let you inspect and edit component state directly. In `winapp perf`, captures now break down Reactor component render costs, wasted renders, and `setState` fan-out. See the [DevTools Reactor guide](https://github.com/microsoft/winappCli/blob/main/docs/guides/devtools-reactor.md).

## Assign `ThemeResource` and `StaticResource` keys live in DevTools

Testing a different theme brush or binding in a running WinUI app no longer requires editing XAML and rebuilding. `winapp devtools set-property` now accepts `{ThemeResource}` and `{StaticResource}` expressions (or `--resource theme|static` with a bare key).

```powershell
winapp devtools set-property CounterText Foreground "{ThemeResource TextFillColorPrimaryBrush}" -a <pid>
winapp devtools set-property CounterText Foreground TextFillColorPrimaryBrush --resource theme -a <pid>
```

<!-- Screenshot placeholder: `winapp devtools set-property` switching a ThemeResource live in a running WinUI app -->

Assigned `{ThemeResource}` values continue updating when you switch between Light and Dark themes, and missing keys or mismatched value types fail cleanly without changing the property. External DevTools clients (such as the VS Code extension) can now assign resources, list matching resource keys, install `{Binding}` paths, and write back through TwoWay bindings over the DevTools protocol. See the [DevTools guide](https://github.com/microsoft/winappCli/blob/main/docs/guides/devtools.md).

## Override MSIX versions and certificate handling in `winapp package`

CI pipelines that derive package versions from git tags previously had to edit `Package.appxmanifest` before running `winapp package`. You can now pass `--version` for a single packaging run without modifying your manifest on disk.

```powershell
# Set a four-part MSIX version for this run only
winapp package .\dist --version 1.4.0.27

# Control what happens when a generated certificate already exists
winapp package .\dist --generate-cert --if-exists skip
```

`--version` requires a four-part MSIX version (`Major.Minor.Build.Revision`, each 0–65535) and rejects invalid values before building. `winapp package --generate-cert` also adds `--if-exists` (`overwrite` by default, `skip` to reuse an existing `.pfx`, or `error` to stop before packing) with clearer guidance when a certificate file already exists. See the [CLI packaging guide](https://github.com/microsoft/winappCli/blob/main/docs/guides/packaging-cli.md).

## Window response-delay timelines and non-admin Store app capture in `winapp perf`

`winapp perf analyze` now reports when a target window was first observed, first visible, and first responding, followed by its longest sampled response-delay intervals. Each interval includes start/end timestamps, window, thread, and probe status so you can narrow XAML and GC queries to the exact window stall.

```powershell
# Capture a packaged (AppContainer) app without running as Administrator
winapp perf start -a calculator
winapp perf stop
winapp perf analyze
```

<!-- Screenshot placeholder: `winapp perf analyze` output showing window first-visible, first-responding, and response-delay timeline intervals -->

Standard (non-admin) users can now run `winapp perf start` against packaged AppContainer apps like Calculator without hitting `StartTrace failed (5)`. WinApp grants write access on the single `trace.etl` file only to that app's sandbox identity. See the [WinUI performance guide](https://github.com/microsoft/winappCli/blob/main/docs/guides/winui-performance.md).

## Other notable changes

- **Localized strings and scale assets in PRI**: `winapp package` now includes root `Strings\*.resw` localized resources and every scale image when generating `resources.pri`.
- **More keyboard and mouse input options**: `winapp ui click` adds `--modifiers`, and `winapp ui send-keys` supports punctuation key names and shifted characters in combos (such as `ctrl+plus` and `ctrl+?`).
- **Faster Windows Sandbox startup**: cold Sandbox starts are about 6 seconds faster, and the Sandbox window stays visible on your desktop when invoked by an agent tool.
- **DevTools inspector polish**: brush colors (including gradient and acrylic brushes) appear in `devtools search --fields`, the inspector remembers its last window size and position, and external clients can host the inspector UI.
- **Plugin directories**: the `winappcli` and `winui` plugins are updated for the Claude and OpenAI plugin directories.

## Bug fixes

- **CLI exit codes and output**: command-line parse errors now return exit code `1`; `init` and `restore` no longer print literal markup tags; `winapp run --watch` keeps working when a new `.cs` file is added.
- **Windows 10 and packaging fixes**: fixed DevTools attachment on Windows 10, allowed MSIX-installed `winapp` to register apps on Windows 10 and Windows 11 22H2, improved `makepri.exe` UTF-16 error decoding, and added plain error messages for wrong PFX passwords and locked files.
- **DevTools stability**: stopped memory growth on repeated inspector selections, fixed blank enum dropdowns, fixed theme switching on page text and title bar buttons, and fixed slow launches when NuGet is unreachable.
- **UI Automation and Sandbox**: `winapp ui focus` restores minimized active windows, `winapp ui invoke` surfaces real app errors, and `winapp ui --on sandbox` works when the Sandbox is full screen or showing a menu or tooltip.
- **Security**: removed vulnerable `System.Text.Json` 11.0.0 (`CVE-2026-128145`).

## Get started today

That's v0.9.0: combined sample and Microsoft Learn search with `winapp ask`, audio and unclipped menu recording, `Microsoft.UI.Reactor` DevTools and performance insights, live resource edits, per-run MSIX versioning, and window response-delay timelines. WinApp CLI is in public preview today, and your feedback shapes each release. Report issues or share ideas on our [GitHub repository](https://github.com/microsoft/winappCli).

**Install via WinGet:**

```powershell
winget install Microsoft.WinAppCLI
```

**Install via npm:**

```powershell
npm install --save-dev @microsoft/winappcli
```

Happy building!
