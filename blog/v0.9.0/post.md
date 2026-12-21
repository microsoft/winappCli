# Windows App Development CLI v0.9: Reactor DevTools & Profiling, `winapp ask`, and More

![WinApp CLI v0.9.0 release hero image](images/winapp-v0-9-header.png)

Windows App Development CLI v0.9 is out today, focusing on deeper debugging for `Microsoft.UI.Reactor` apps, faster documentation lookup from the terminal, and smoother recording and profiling workflows. What's new in this release:

- **`Microsoft.UI.Reactor` in DevTools and `winapp perf`**: inspect Reactor components with C# source locations, tweak component state live, and track wasted renders.
- **`winapp ask`**: search local WinUI samples and Microsoft Learn docs from a single command.
- **Audio and unclipped menus in `winapp ui record`**: record app, system, or Windows Sandbox audio into the MP4, and keep flyouts past the window edge in frame.
- **Live resource and binding edits in DevTools**: assign `{ThemeResource}` and `{StaticResource}` keys with `winapp devtools set-property`, plus binding installation and write-back over the protocol.
- **Cleaner CI packaging**: override MSIX versions per run with `winapp package --version`, and control existing dev certs with `--generate-cert --if-exists`.
- **Window response-delay timelines and non-admin Store app profiling**: spot UI stalls in `winapp perf analyze` and capture AppContainer apps without running as Administrator.

Grab it with `winget install Microsoft.WinAppCLI`, or head to [the repo](https://github.com/microsoft/winappCli) for npm and other install options.

Below is a closer look at each change.

## Inspect and profile `Microsoft.UI.Reactor` apps

WinUI DevTools and `winapp perf` now understand `Microsoft.UI.Reactor` (experimental), the pure-C# component framework for WinUI. Because Reactor apps don't use XAML, DevTools used to show only raw WinUI controls with no link back to your code.

In v0.9.0, `inspect`, `search`, and `live` display Reactor components right next to the controls they render, complete with the C# file and line that created each one. You can target components directly with selectors like `<Counter>/Button`, `key=t1`, and `App.cs:35`.

```powershell
# Inspect Reactor components alongside the WinUI controls they render
winapp devtools inspect -a MyReactorApp

# Read and update component state live
winapp devtools get-state "<Counter>" -a MyReactorApp
winapp devtools set-state "<Counter>" count 42 -a MyReactorApp
```

![winapp devtools inspect and get-state output on a Microsoft.UI.Reactor app showing component hierarchy, C# file and line locations, and live hook state](images/winapp-v0-9-reactor-devtools.png)

A new set of DevTools commands (`get-state`, `set-state`, `rerender`, `invoke-handler`, `get-resource`, `set-resource`, and `logs`) lets you inspect and tweak component state on the fly without rebuilding. Over in `winapp perf`, captures now break down Reactor render costs, wasted renders, and `setState` fan-out so you can see which state updates are doing extra work. Read more in the [DevTools Reactor guide](https://github.com/microsoft/winappCli/blob/main/docs/guides/devtools-reactor.md).

## Search WinUI samples and Microsoft Learn with `winapp ask`

Where `winapp find-ui` searches local WinUI samples, the new `winapp ask` searches both local samples and Microsoft Learn in one shot. You get matching sample IDs first, followed by up to three Learn links with short excerpts—handy whether you're typing it yourself or letting an AI coding agent look up a Windows feature.

```powershell
winapp ask "how do I add a jump list?"
```

![winapp ask terminal output returning matching local WinUI Gallery sample IDs and three Microsoft Learn documentation excerpts](images/winapp-v0-9-ask.png)

It's plain search rather than an LLM summary, so short, focused queries work best. `winapp find-ui` is still there when you want an offline, sample-only lookup; since `winapp ask` sends your query to Microsoft Learn, keep secrets and private project text out of it. If Learn is unreachable or times out, you still get the local sample matches along with the error details. Check the [CLI usage reference](https://github.com/microsoft/winappCli/blob/main/docs/usage.md) for the full set of flags, including `--json`.

## Improvements to other features

### Live `ThemeResource` and `StaticResource` edits in DevTools

`winapp devtools set-property` now accepts `{ThemeResource}` and `{StaticResource}` expressions directly (or a bare key with `--resource theme|static`), so you can test theme brushes live without editing XAML and rebuilding.

```powershell
winapp devtools set-property CounterText Foreground "{ThemeResource TextFillColorPrimaryBrush}" -a <pid>
```

![winapp devtools set-property and get-property terminal output assigning ThemeResource AccentTextFillColorPrimaryBrush live on a running WinUI app](images/winapp-v0-9-theme-resource.png)

Assigned `{ThemeResource}` values keep responding when you flip between Light and Dark themes, and external DevTools clients like the VS Code extension can now assign resources, list matching keys, install `{Binding}` paths, and write back through TwoWay bindings over the protocol. Details are in the [DevTools guide](https://github.com/microsoft/winappCli/blob/main/docs/guides/devtools.md).

### Audio and unclipped menus in `winapp ui record`

`winapp ui record` now captures synchronized AAC audio (`--audio app`, `--audio system`, or `--audio` with `--on sandbox` / `winapp target record --audio`) and fails with `audio_unavailable` instead of silently writing a muted MP4. Recordings also expand up to 400 px past the window edge by default (`--padding auto`) so `MenuFlyout`s and popups don't get clipped, or you can set a fixed `--padding <px>` with `--background` for framed demos.

```powershell
winapp ui record -a calculator --audio app --padding 40 --background "#1e1e1e" -o demo.mp4
winapp ui record -a MyApp --on sandbox --audio --duration-sec 15 -o narrator-test.mp4
```

Sandbox recordings still default to `--padding 0`; pass `--padding auto` with `--duration-sec` when you want menus past the edge. Full options are in the [UI Automation guide](https://github.com/microsoft/winappCli/blob/main/docs/ui-automation.md).

### Per-run MSIX versions and certificate handling in `winapp package`

CI pipelines that derive versions from git tags can now pass `--version` to override the four-part MSIX version (`Major.Minor.Build.Revision`) for a single run without touching `Package.appxmanifest` on disk. `--generate-cert` also adds `--if-exists` (`overwrite`, `skip`, or `error`) to control what happens when a `.pfx` is already there.

```powershell
winapp package .\dist --version 1.4.0.27 --generate-cert --if-exists skip
```

Both options are covered in the [CLI packaging guide](https://github.com/microsoft/winappCli/blob/main/docs/guides/packaging-cli.md).

### Response-delay timelines and non-admin Store app capture in `winapp perf`

`winapp perf analyze` now shows when a window was first observed, first visible, and first responding, followed by its longest sampled response-delay intervals so you can zoom XAML and GC queries straight onto a UI stall. You can also run `winapp perf start` against packaged AppContainer apps like Calculator from a standard (non-admin) terminal without hitting `StartTrace failed (5)`.

```powershell
winapp perf start -a calculator --output .\perf-trace
winapp perf stop <capture-id>
winapp perf analyze .\perf-trace
```

![winapp perf analyze output showing the Window experience timeline, UI-thread activity breakdown, and detailed XAML frame summary](images/winapp-v0-9-perf-analyze.png)

See the [WinUI performance guide](https://github.com/microsoft/winappCli/blob/main/docs/guides/winui-performance.md) for the full workflow.

## Other notable changes

- **Localized strings and scale assets in PRI**: `winapp package` now picks up root `Strings\*.resw` files and every scale image when building `resources.pri`.
- **Richer keyboard and mouse input**: `winapp ui click` adds `--modifiers`, and `winapp ui send-keys` now handles punctuation key names and shifted characters in combos like `ctrl+plus` and `ctrl+?`.
- **Faster Windows Sandbox startup**: cold starts are roughly 6 seconds quicker, and the Sandbox window stays visible on your desktop when an agent invokes it.
- **DevTools inspector polish**: brush colors (including gradient and acrylic) now show up in `devtools search --fields`, the inspector remembers its window size and position, and external clients can host the inspector UI.
- **Plugin directories**: updated the `winappcli` and `winui` plugins for the Claude and OpenAI plugin directories.

## Bug fixes

- **CLI behavior**: parse errors now return exit code `1`; `init` and `restore` no longer print raw markup tags; `winapp run --watch` keeps watching after you add a new `.cs` file.
- **Windows 10 and packaging**: fixed DevTools attachment on Windows 10, fixed app registration for MSIX-installed `winapp` on Windows 10 and Windows 11 22H2, improved `makepri.exe` UTF-16 error output, and added plain error messages for wrong PFX passwords and locked files.
- **DevTools**: plugged a memory leak on repeated inspector selections, fixed blank enum dropdowns, fixed theme switching on page text and title bar buttons, and sped up launches when NuGet isn't reachable.
- **UI Automation and Sandbox**: `winapp ui focus` restores minimized active windows, `winapp ui invoke` surfaces real app errors, and `winapp ui --on sandbox` works when the Sandbox is full screen or showing a menu or tooltip.
- **Security**: removed vulnerable `System.Text.Json` 11.0.0 (`CVE-2026-128145`).

## Get started today

That's v0.9.0: `Microsoft.UI.Reactor` DevTools and perf support, combined sample and Learn search with `winapp ask`, audio and unclipped menu recording, live resource edits, per-run MSIX versioning, and window response-delay timelines. WinApp CLI is in public preview, and your feedback shapes every release—file issues or share ideas on our [GitHub repository](https://github.com/microsoft/winappCli).

**Install via WinGet:**

```powershell
winget install Microsoft.WinAppCLI
```

**Install via npm:**

```powershell
npm install --save-dev @microsoft/winappcli
```

Happy building!
