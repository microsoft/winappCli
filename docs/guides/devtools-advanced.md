# Advanced DevTools

This page is the reference behind [Inspect a WinUI app with DevTools](devtools.md):
Windows Sandbox, attaching to a running app, targeting, query rules, comment storage,
source locations, JSON output, the protocol and troubleshooting.

## Inspect inside Windows Sandbox

```powershell
$run = winapp run . --on sandbox --devtools on --detach --json | ConvertFrom-Json
winapp devtools inspect --on sandbox --app $run.appSelector
winapp devtools comments list --status open --json
```

Complete the [Windows Sandbox prerequisites](../sandbox-execution.md#before-you-start)
first. The project builds on your machine; the app, toolbar and inspector run in
Sandbox. DevTools is off by default there, so pass `--devtools on` (or `headless`). It
needs a project with XAML sources or a [Reactor](devtools-reactor.md) project;
build-output folders and .NET file-based apps aren't supported. Host and guest need
matching winapp and DevTools engines.

Use `--on sandbox --app <pid>` with a PID from `winapp devtools list --on sandbox`, or
the returned `appSelector`. Discovery doesn't start or repair Sandbox: after it is
recreated or the app exits, relaunch. Never pass a guest PID to a local command.

Only your project's XAML files are copied into a read-only snapshot in the guest; rebuild
and relaunch after changing source. Comments written in the guest are saved in the host
project's store, and the UI reports success only after the host confirms. They survive
Sandbox, so read them on the host without `--on sandbox`:

```powershell
winapp devtools comments list --source-root C:\src\MyApp
```

A Reactor project can launch with or without XAML files; its `.cs` files (outside
`bin`, `obj` and hidden folders) are copied with its XAML, so comments in the guest
anchor to C# call sites.

To attach to an app already running in the guest, use `winapp devtools list --on
sandbox --include-available`, then `winapp devtools attach --on sandbox --app <pid>`.
Late attachment has the limits below and no host comment mapping.

## Attach to an app that is already running

```powershell
winapp devtools list --include-available
winapp devtools attach --pid 12345 --overlay --source-root C:\src\MyApp
winapp devtools inspect -a 12345 --all
```

`list` doesn't inject anything, and lists only WinUI 3 apps (not WinUI 2 apps or
Windows itself); `attach` refuses the same processes. `attach` loads DevTools into the
process without restarting it, headless unless you add `--overlay` (toolbar) or
`--show-window` (inspector). It stays until the app exits. Other commands never inject on
their own: attach first, or add `--attach`. `-a` takes a PID, process name or window
title; `-w` takes a window handle.

An app started without `winapp run` has no project folder, so comments left in it aren't
saved until you pass `--source-root <project folder>` (the folder with its project file).
They then go to the same [comment store](#comment-storage-and-advanced-authoring) as with
`winapp run`, so both show the same comments and markers.

For a .NET 8 or later app, `attach` also loads the managed agent, so binding
diagnosis and the Reactor component tree, state and handlers work as they do after
`winapp run`. `attach` prints `Managed agent: loaded` (`"managedAgent": "loaded"`
with `--json`). It loads the agent only into an app that runs as you at your
integrity level, so it skips an elevated app. When the agent can't load, `attach`
still succeeds and says why:

| Message says | What to do |
|---|---|
| `turns off .NET startup hooks` | Run a Debug build, or set `<StartupHookSupport>true</StartupHookSupport>`. Trimmed builds turn them off. |
| `no .NET diagnostics port` | The app sets `DOTNET_EnableDiagnostics=0`. Relaunch it with `winapp run`. |
| `needs .NET 8 or later` | Relaunch the app with `winapp run`. |
| `same user and integrity level` | Attach from a terminal that runs as the app's user, at the app's elevation. |

Native AOT and C++ apps have no .NET runtime to load the agent into: `attach` reports
`"managedAgent": "none"`, binding diagnosis reports `unavailable`, and native tree and
property inspection still work. A Reactor app launched by `winapp run` still shows its
components, call sites and C# names without the agent; see
[Native AOT, trimmed and attached apps](devtools-reactor.md#native-aot-trimmed-and-attached-apps).
Late attachment can't recover what is recorded only at launch: XAML source locations
and Reactor C# call sites. Connections are local-only.

### Visual UI prerequisites

The toolbar and inspector use the app's WinUI XAML metadata and theme resources. If the
app doesn't merge `XamlControlsResources` into its application resources (standard WinUI
templates do), the overlay fails with the runtime's error, such as a missing
`AcrylicBackgroundFillColorDefaultBrush`, and the app stays inspectable headless:

```powershell
winapp run . --devtools headless
```

For a custom C++/WinRT startup, delegate `IXamlMetadataProvider` to
`Microsoft.UI.Xaml.XamlTypeInfo.XamlControlsXamlMetaDataProvider` and merge
`XamlControlsResources`.

## Target a window or subtree

```powershell
winapp devtools call Surface.list -a 12345
winapp devtools inspect --window 657922 -a 12345
winapp devtools search --root 9001 --of-type TextBlock --fields Text -a 12345
```

`--window` takes a `window` value from `Surface.list`; `--root` takes an element handle
from `inspect`. Both constrain searches, reads and writes; a closed window or a handle
from another window fails instead of falling back to the whole process. Handles belong
to the current live tree: inspect again after the app replaces an element or restarts.

## Query targeting

`--of-type` matches an exact runtime type. Repeat `--with` for AND; quote each
predicate. `search` matches text from realized elements, not bindings; when nothing in
your XAML matches, it searches the whole tree (for example, items created from data)
and says so. A search with no match exits nonzero.

`--with 'Background==#123456'` compares a brush's solid color, not its appearance on
screen. A `LinearGradientBrush` or `AcrylicBrush` never equals a solid color, so `==`
excludes it and `!=` includes it without making the search incomplete. A solid
brush whose color can't be read still counts as unknown.

`get-property` and `set-property` with `--of-type`/`--with` instead of a selector need
exactly one provable match. Zero, several, unreadable or truncated matches refuse the
operation and list each candidate's predicate results. To get past a refusal, narrow the
query with `--root`, `--window`, or another `--with` that rules out the listed
candidates, then run it again. A value set to nothing (null) doesn't equal or contain a
non-empty value, so `--with 'AutomationProperties.AutomationId==Save'` skips Buttons
with no AutomationId. A null that comes from a binding still counts as unknown. A query
write rechecks its target in the app before writing. If it times out, the outcome is
indeterminate: read the property to check, and don't retry automatically.

## Source locations

`get-source` prints the element's declaration, such as `FocusPanel.xaml:24-26`, then the
tag. If the file changed since the build, or the declaration can't be confirmed, it
says so instead. When compiler output is missing, DevTools may show a **likely source**.
A comment on it is saved only after you confirm it:

```powershell
winapp devtools comments add <element> --app 12345 --text "Review this" --confirm-likely-source
```

`diagnose-binding` evaluates path and types at that moment, not change notifications. It
can run source getters and converters, never `ConvertBack` or setters. Different source
and target values don't prove a fault. A confirmed authored literal reports `none`;
without authored source information, no observed runtime binding instead reports
`unavailable` and exits with code 1 because compiled `{x:Bind}` may be present.

## Comment storage and advanced authoring

Comments are saved in `.winapp/ui-comments.json` at the repository root, or in the
source directory when there is no repository. An app launched without a project, such as
a C++ app from its build output, keeps them in the folder you ran `winapp run` from; it
shows them in its list and count but can't place markers.

```powershell
winapp devtools comments add SaveButton -a 12345 --text "Make this label clearer"
```

- `--from-selection` comments on the element picked in the toolbar.
- `--file`, `--name` and `--text` work without a running app; a `--name` that matches
  one element in the file anchors to it.
- `--file App.cs --line 35` in a Reactor project anchors to the one Reactor call site on
  that line (`--column` picks among several). In other projects a `.cs` file keeps the
  plain file and line.
- `--id <id>` replaces that comment; with `--from-selection` or `--from-element` and no
  `--text`, it re-anchors the comment and keeps its text. `delete <id>` removes it.
- `--source-root <dir>` picks the project; `list --project` filters a shared store;
  `list`, `get`, `update` and `delete` with `-a <pid>` use that app's project, even
  from another folder. An explicit `--source-root` takes precedence. Comment reads
  never take `--on`.

If the app's DevTools connection is unavailable, these commands fail rather than
read or change the current folder's store. Launch with `--devtools on`, or choose
the saved store without reading the app's project folder:

```powershell
winapp devtools comments list --source-root C:\src\MyApp
```

A comment captured from a live element also records its AutomationId
(`anchor.identity.automationId`), window title (`context.windowTitle`), style
(`context.style`) and brushes (`context.brushes`: value, where it comes from, and the
resource key and file when your project set it).
A name, type or AutomationId that contradicts the captured value is rejected:
capturing `SaveButton` with `--name OtherButton` fails without saving. Matching values and
options such as `--kind` or `--property` are allowed; manual authoring is unchanged.

Changes refresh markers in running DevTools apps for the same project, Sandbox included;
`update` and `delete` also refresh the app selected with `--app <pid>`. A failed marker refresh warns
but doesn't undo the save. A corrupt store is left untouched. In the app, **Saving...**
isn't confirmation; the **Comment saved** notice is, and a failed save keeps your draft.

Comments created offline can acquire markers when you launch or refresh the app:

```powershell
winapp devtools comments add --file MainWindow.xaml --name SaveButton --text "Make this label clearer"
winapp run . --devtools on
```

The saved declaration must still match the source, and DevTools must verify one live
instance of that declaration. Template instances, repeated names, changed source and
unverified compiler output leave the comment unplaced and report why. Rebuild and
relaunch for stale build output; re-add the comment if its source declaration changed.
This also applies to the host comments shown in Sandbox. Refreshing never changes a
saved comment's identity.

## Element references

`get-property` (without a property name) and the DevTools window's **References**
section list the elements this element points at, and the ones that point at it,
through `AutomationProperties.LabeledBy`, `DescribedBy`, `FlowsTo`, `FlowsFrom` and
`XYFocusUp`/`Down`/`Left`/`Right`, whether XAML or Reactor's `.LabeledBy()` and
`.XYFocusRight()` set them:

```text
  References:
    XYFocusRight → Button Clear all  ↺ cycle
    Button Clear all → this (XYFocusRight)  ↺ cycle
```

`↺ cycle` means following the same property comes back to this element. `--json`
returns the edges as `references`, with each target's handle.

A target that exists but isn't in the live tree, such as a label on an unselected tab
or in a closed popup, reads `LabeledBy → TextBlock (not shown)`; in `--json` the edge
has `pending: true` and no handle.

In a Reactor app, a reference can also name an element that hasn't been created yet, such
as a button on a tab that isn't open. The line names the element Reactor expects and
says it isn't shown (`XYFocusRight → Button (not shown)`), the same way.

## Look up and change resources

```powershell
winapp devtools get-resource AccentFillColorDefaultBrush
winapp devtools set-resource AccentFillColorDefaultBrush "#FFC42B1C" --scope app
```

`get-resource <key> [selector]` shows where a resource key resolves for an element
(the window's content when you pass no selector) and its value for that element's
theme: the element's resources, its ancestors', then the application's.
`set-resource <key> <value> [selector]` changes it live. With `--scope app` (the
default without a selector) it replaces the key where the application defines it,
for the current theme; with `--scope element` (the default with a selector) it adds
or replaces the key in that element's own resources. Brushes and colors take
`#RRGGBB` or `#AARRGGBB`; other values are parsed to the key's current type.

`{ThemeResource}` references and Reactor `ThemeRef`s pick up the new value;
`{StaticResource}` references keep the value they loaded. The change is in memory
only; restart the app to undo it. Both commands work in XAML and Reactor apps that run on
.NET with the managed DevTools agent loaded (`winapp run --devtools on` or
`winapp devtools attach`), not in Native AOT or C++ apps.

`set-resource` reads the value back after the app has re-rendered. If the app's own
code sets the key again on every render (a Reactor `.Set(b => b.Resources[...] = ...)`),
the command fails with `resource-reverted` and shows the value that is live now and,
when known, the C# line that creates the element; change the key in that code instead.
A new `--scope app` key in an app whose `Application.Resources` is a
`XamlControlsResources` (as in Reactor apps) goes into a dictionary merged into it.

## JSON output

`winapp run --json`'s `devTools` fields are listed under [devtools](../usage.md#devtools) in the
command reference; `source` is `explicit`, `setting`, `default`, `ci`, `option` or `not-winui`.

Live commands return `ok`, `processId` and an `error` object; `attach` and comment
commands return a string `error`. Check the exit code and `ok`. Elements carry `file`,
and when confirmed `line`, `endLine` and `column`. `set-property` reports `valueSource`,
`binding`, `authored`, `chain` (every competing value, `winner` marking the effective
one) and `replacedBinding`. `valueSource` is `DevTools` for a value you changed live with
DevTools, until you clear, undo or restore it, or the app sets that property itself. Password values add `"redacted": true`.

Query failures use the same `error` object, for example
`"error": {"code": 0, "token": "no-match", "message": "no-match"}`.
Use `error.token` to branch on the failure. Query `scope.rootHandle` reports the
effective subtree root, including `--root`; `"0"` means no single subtree root.

## Use the DevTools protocol

`call` runs methods advertised by `DevTools.negotiate`. `name=value` passes a string;
`name:=value` passes JSON:

```powershell
winapp devtools call DevTools.negotiate -a 12345
winapp devtools call VisualTree.enumerate depth:=4 -a 12345
```

`call` doesn't resolve selectors: pass the numeric `handle` string from `inspect --json`
as `handle=123`. The protocol is experimental (`protocolVersion` `"0"`); methods may
change. `Overlay.getState` reports where the toolbar is hosted: `uiLayer` (above the app)
or `popup`, a fallback that sits under the app's open dialogs.

A client that keeps its connection open can subscribe instead of polling.
`Comment.enable` sends `Comment.changed` when the app's comments change, from any client,
the CLI or the toolbar, for example `{"reason":"added","id":"c1","total":3}`.
`Surface.enable` sends `Surface.changed` when an app window opens or closes, or the
active surface changes, for example
`{"reason":"added","surfaceCount":2,"activeSurface":"MainWindow"}`. `reason` is left
out when several things changed at once; read `Comment.list` or `Surface.list` for the
full state. `Focus.changed` names the focused element's `type` and `name` (its x:Name)
with its `handle`. `Surface.setActive` fails with `surface-unsupported` for a window
whose content has no layout panel; list its elements with `VisualTree.enumerate` and
the `rootHandle` from `Surface.list`. When `.winapp/ui-comments.json` can't be read,
`Comment.list` fails with `comment-store-corrupt` and the same message
`winapp devtools comments list` shows; once the file is fixed or deleted, the next
`Comment.list` lists the comments again.
`Selection.arm` brings the app's window to the front, so the next click lands in the app.
Writing a property's XAML value back with `HotReload.setProperty` makes `Property.get`
report it as XAML (`Local`) again instead of a DevTools edit.

In a Reactor app, `Reactor.enable` subscribes the connection to `Reactor.changed`
events: state changes, unmounts, render and swallowed errors, warnings, hot reload
and windows opening or closing, each with a `kind` and `level`. Pass `renders:=true`
to also receive each batch of component renders with the elements' handles; this is
off by default because it is the costly one. `Reactor.logs` returns the warnings and
errors kept since launch (`since:=<seq>` for newer ones, `level=error|warning|info`).

```powershell
winapp devtools call Reactor.logs level=error -a 12345
```

### Read a binding path natively

```powershell
winapp devtools call Binding.walk handle=123 prop=Text -a 12345
```

This needs no .NET hook. It checks path getters only; `unknown`, `path-unavailable` and
`not-probeable` are limits of the walker, not a broken binding.

### Capture and restore a binding

```powershell
winapp devtools call Binding.capture handle=123 prop=Content -a 12345
winapp devtools set-property 123 Content "Temporary label" -a 12345
winapp devtools call Binding.restore handle=123 prop=Content -a 12345
```

Restoring an `{x:Bind}` re-applies every compiled binding on its owner, so it asks for
`confirmOwnerRebind:=true`. `writesThrough` in the capture says whether edits reach the
source; restore re-reads the source and is not an undo. The inspector offers **Restore
binding** on a property you edited. `Binding.clearValue` (managed) and
`HotReload.clearProperty` (native) clear a local value.

### Assign a resource or a binding

These do what the inspector's resource and binding editors do. Each takes `handle` or
`name`, like `HotReload.setProperty`:

```powershell
winapp devtools call Resource.assign handle=123 prop=Foreground key=AccentBrush theme:=true -a 12345
winapp devtools call Binding.install handle=123 prop=Text path=Vm.Title mode=TwoWay -a 12345
winapp devtools call Binding.writeSource handle=123 prop=Text value="Draft" -a 12345
```

- `Resource.list handle=123 prop=Foreground` lists the keys whose values fit the property:
  the ones in scope from the element up to the application, then keys its XAML uses, then
  the WinUI theme brushes. `partial: true` means some dictionaries couldn't be read or the
  list hit its size limit.
- `Resource.assign` sets a `{StaticResource}` key, or a `{ThemeResource}` key with
  `theme:=true`. An unknown key fails with `resource-not-found` and puts back the previous
  value; `error.data.restored` says whether that worked. Over a binding DevTools can't save
  (for example in a C++ app, which has no managed agent), it only tries keys it finds in the
  resource dictionaries in scope. Any other key fails with `resource-unconfirmed` and
  changes nothing; clear the property first to assign it anyway. Over a TwoWay `{x:Bind}`,
  the new value can reach the app's data, which undo doesn't put back; `warning` says so.
- `Binding.walk handle=123 prop=Text path=Vm.Title` checks a path before you install it. It
  takes `handle` only, not `name`. `resolves` says whether the path resolves against the
  DataContext, and `verdict` says why not. A path whose last property exists but is null
  resolves. A path through a password fails with `refused-secret`, as `Binding.install` does.
- `Binding.install` replaces the property's binding with a new `{Binding}` on the
  DataContext. Use it to switch an `{x:Bind}` property to `{Binding}`; the app's compiled
  bindings can still overwrite the property when they next update. Converter, source and
  other options are not kept; `warning` lists them. It takes property paths only, such as
  `Account.Name`; an indexed path like `Items[0]` fails with `bad-path`. A path that reads
  a password, or whose value prints one (such as a record with a `Password` member, a list
  of such records, or a dictionary with a `Password` key), fails with `refused-secret`.
  DevTools puts the previous value back when it can; the message says if it couldn't, or
  if it had to refresh the page's compiled bindings to do it.
- `Binding.writeSource` writes through a TwoWay `{Binding}` to its source and keeps the
  binding. It needs the managed agent, which `winapp run --devtools on` and
  `winapp devtools attach` load into a .NET app. It has no `undo`: by the time you undo,
  the binding may point at another record. To put the value back, call it again with
  `sourceBefore`. That field is missing when the old value has no text form (for example
  null) or is very long.

When `Binding.install` or `Binding.writeSource` can't make the change, or `Resource.assign`
can't remove a binding before assigning a key, it fails with `binding-unavailable` and the
error message says why. `Binding.install` also fails this way, and puts the previous value
back, when the app's DevTools agent doesn't answer its password check (for example while
the app is busy); try again.

`Resource.assign` and `Binding.install` return `before`, `after` and `undo`: the calls to
run, in order, to put back what the edit replaced. For example, undoing `Binding.install`
over the text `Hello` first clears the new binding, so the old text isn't written into the
app's data:

```json
"undo": [
  {"method": "HotReload.clearProperty", "params": {"handle": "123", "prop": "Text"}},
  {"method": "HotReload.setProperty", "params": {"handle": "123", "prop": "Text", "type": "String", "value": "Hello"}}
]
```

In a .NET app with the managed agent, replacing an app binding or `{x:Bind}` saves it
first, so `undo` ends with `Binding.restore`, which puts that saved binding back. A later
`Binding.capture` doesn't replace it. For `{x:Bind}` it passes `confirmOwnerRebind`, which
refreshes every
compiled binding on the owner. When nothing can be put back exactly (no managed agent, or a
brush with partial opacity), `undo` is empty and `undoReason` says why. Changes apply to the
running app only; your .xaml is unchanged.

## Troubleshooting

The common cases are in [When something fails](devtools.md#when-something-fails).

- **Windows App Runtime not found:** check the target is a running WinUI 3 app, or set
  `WINAPP_DEVTOOLS_FRAMEWORKUDK` to its `Microsoft.Internal.FrameworkUdk.dll` (local, no
  links).
- **Staging refused:** a packaged winapp stages the engine in `%USERPROFILE%\.winapp\engine`;
  check that path isn't redirected by a link and isn't held by an app.
- **Transport limit:** the engine path beside `winapp.exe` must be under 260 characters;
  install winapp at a shorter path.
- **Sandbox launch failed:** keep the reported diagnostics path; don't reuse selectors
  from an earlier run. Set `WINAPP_DEVTOOLS_LOG=1` before launch for crash diagnostics
  (dumps may contain app memory).

### An app whose alias starts a launcher

When the app's execution alias starts a different exe (a launcher) than its main
executable, `winapp run --devtools on` can't start the app. Start it through its own alias
with source info turned on, then attach:

```powershell
$env:ENABLE_XAML_DIAGNOSTICS_SOURCE_INFO = 1
my-app-alias.exe
winapp devtools attach --pid <pid> --source-root <project folder>
```

The run's error message prints these commands with the app's real alias. Every element
then shows its XAML file, **Just my XAML** works, and comments link to their files.
Elements have no line numbers: those need the source capture that `winapp run` does.
