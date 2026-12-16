# Inspect a WinUI app with DevTools

DevTools lets you inspect a running WinUI 3 app, try live property changes, diagnose
bindings, and leave comments on elements for an agent to turn into code changes. For
Sandbox, attaching to a running app, query targeting, comment storage, the protocol
and troubleshooting, see [Advanced DevTools](devtools-advanced.md). Every command's
`--help` lists its options and examples. For an app built with Microsoft.UI.Reactor, see
[Inspect a Reactor app](devtools-reactor.md).

The DevTools window needs Windows App SDK 1.7 or later. In an app that uses an older
version, the window doesn't open, and DevTools shows a message that names the required
version.

## Get started

1. From your WinUI project directory, build and launch the app:

   ```powershell
   winapp run .
   ```

   The app opens with the DevTools toolbar in a corner. The command waits for the app;
   cancelling it stops the app it launched.

2. Select **Comments** on the toolbar, then click an element in your app. The comment
   panel opens next to it, showing where the element is declared.

   ![The comment panel on a selected button](../images/devtools-comment-panel.png)

3. Type a note and save it. A **Comment saved** notice appears and the comments count
   goes up. To comment on another element, click it: what you typed is saved and the
   panel moves.

4. To inspect an element, select **Select element** and click it. The DevTools window
   opens beside your app with the element tree, properties, bindings and layout.

   ![The DevTools inspector window with the element tree and properties](../images/devtools-inspector.png)

   Choose **Properties** to filter and edit values, or **Layout** to see the spacing
   diagram and size details. The tab stays selected when you choose another element.
   The element name, source and Comment action are shared by both tabs.

   Click anywhere in a property's header, such as **Height Auto**, to expand or
   collapse it. With the keyboard, Tab to the header and press Enter or Space.
   Tab again to reach its editors; editing does not collapse the property.

5. Ask your agent to read the comments and make the changes:

   ```powershell
   winapp devtools comments list
   ```

### Turn DevTools on or off

`winapp run` starts DevTools for a WinUI project: a `.csproj` with `UseWinUI`, or a
C++ `.vcxproj` that uses the Windows App SDK and has XAML pages. It prints one line
saying so and how to turn it off. It doesn't start DevTools in CI (when `CI` is set),
with `--no-launch`, `--without-alias`, `--profile` or `--on sandbox`, or for a build-output folder,
a .NET file-based app or a project that isn't WinUI.

For one run, pass `--devtools on`, `--devtools headless` or `--devtools off`.
`headless` draws nothing in your app until you press **Ctrl+Shift+F12**; `winapp
devtools` commands still work. With `dotnet run` and the
`Microsoft.Windows.SDK.BuildTools.WinApp` package, use an MSBuild property:

```powershell
dotnet run -p:WinAppRunDevTools=off      # or headless, or on
```

Open **⋯ > Settings** on the toolbar, or select **Settings** at the bottom of
the DevTools window's navigation rail. Under **Launch preferences**, turn off
**Start DevTools by default** to skip DevTools, or leave it on and turn off
**Show toolbar on launch** to start headless. These choices apply to future
`winapp run` launches across your projects, not the current app.

The CLI changes the same setting. If DevTools is off and you can't reach Settings,
turn it back on with `winapp config set run.devtools on`:

```powershell
winapp config set run.devtools off    # or headless, or on
winapp config unset run.devtools      # back to the default, on
```

If DevTools can't start in a run where you didn't pass `--devtools`, the app runs
without it and winapp says why; with `--devtools on` or `headless`, that's an error.
For a known WPF-only or Windows Forms-only project, or a build-output folder that
isn't a WinUI 3 app, `--devtools on` or `headless` fails before launch: DevTools
requires WinUI 3. Use `winapp run . --devtools off` to run it without DevTools. Apps that host WinUI alongside another framework and
targets whose framework isn't known are still checked when DevTools attaches.

With `--devtools on` or `headless`, `run` checks the required DevTools engine before
closing a running app for the replacement launch ([details](../usage.md#run)). If
that check fails, the running app stays open and no replacement starts. Without
`--devtools`, the normal replacement launch continues without DevTools.

## Use the toolbar

- **Select element** shows the element you click in the DevTools window, then turns
  picking off. Your next click reaches the app. Select **Select element** again to
  inspect another element, or press **Esc** before picking to cancel.
- **Comments** opens the comment panel on the element you click. It shows where the
  element is declared: its XAML file and line, or a Reactor element's C# call site.
- Clicking a control's template part or generated text selects the control from your
  XAML; turn off **Just my XAML** in the DevTools window to pick the parts themselves.
  In a Reactor app the toggle is named **Just my code** and keeps you on elements your
  C# created.
- Saved comments show as markers on their elements; the arrow beside **Comments**
  lists them and hides or shows the markers.
- **Record performance** opens [Performance](#find-slow-frames) and starts recording.
  Select it again to stop.
- **Ctrl+Shift+F12** brings back a hidden toolbar; **⋯** hides it, keeps it open, or
  opens [Settings](#turn-devtools-on-or-off).
- In a [Reactor app](devtools-reactor.md), a red count shows render errors and keyed-list
  warnings since launch, and **Highlight updates** outlines components as they re-render.
- When collapsed, the toolbar reads **DevTools**. It reads **Picking** or **Commenting** while that mode is on,
  because then your clicks go to DevTools instead of the app.
- `winapp ui screenshot` leaves the toolbar, markers and comment panel out of the image.

In the **Visual tree**, press **Tab** to enter the tree, then **Up arrow** or
**Down arrow** to move between rows. **Enter** or **Space** selects a row.
**Right arrow** expands a collapsed row or moves to its first child.
**Left arrow** collapses an expanded row or moves to its parent.
Press **Tab** again to leave the tree.

While the tree filter contains text, all matching rows stay visible and expansion
is disabled. Clear the filter to expand or collapse rows again.

In a property's resource-key editor, type part of a key, then click a suggestion
or choose it with **Down arrow** and **Enter**. Choosing fills the field without
changing the app. Press **Enter** again or select **Apply** to assign the resource.

### Find slow frames

Select **Performance > Record** in the DevTools window, use your app, then select
**Stop**. Recording stops automatically after 30 seconds. The window keeps the
last five recordings in memory.

Select a frame to see how long WinUI took to render it and the nearest process
CPU, GPU and memory readings. **Slow frames** shows renders over 16.7 ms, the
budget at 60 Hz. These measurements include DevTools, not just your app.
**Copy for Copilot** copies the selected measurements to the clipboard.

**Snapshots** compares visual tree counts at the start and end. Select a type
and choose **Show example in visual tree** to inspect a live element. A change
in count doesn't identify the cause of a slow frame. For layout and rendering
breakdowns or startup, [record a trace](winui-performance.md).

### Drive the toolbar with `winapp ui`

`winapp ui inspect` and `winapp ui search` describe your app, so they leave the toolbar
out unless you search for one of its exact AutomationIds. List it, then act on it by
AutomationId instead of screen position:

```powershell
winapp ui inspect DevToolsOverlay -a <app> -i
winapp ui invoke DevToolsToolbarExpand -a <app>       # open the collapsed toolbar
winapp ui invoke DevToolsToolbarOpenWindow -a <app>   # open the DevTools window
```

| Control | AutomationId |
|---|---|
| Collapsed toolbar (**DevTools**) | `DevToolsToolbarExpand` |
| **Select element** | `DevToolsToolbarPick` |
| **Comments** (`--action expand` opens its menu) | `DevToolsToolbarComments` |
| **Layout adorners** | `DevToolsToolbarLayout` |
| **Switch app theme** | `DevToolsToolbarTheme` |
| **Highlight updates** ([Reactor apps](devtools-reactor.md) only) | `DevToolsToolbarHighlightUpdates` |
| **Record performance** | `DevToolsToolbarRecord` |
| **Open DevTools window** | `DevToolsToolbarOpenWindow` |
| **⋯** | `DevToolsToolbarMore` |
| Comments menu: **Open comments list**, **Show comment markers** | `DevToolsCommentsMenuOpenList`, `DevToolsCommentsMenuShowMarkers` |
| **⋯** menu: **Hide toolbar**, **Keep toolbar open**, **Settings** | `DevToolsMenuHideToolbar`, `DevToolsMenuKeepToolbarOpen`, `DevToolsMenuSettings` |

Toolbar buttons exist only while the toolbar is open, and menu items only while their
menu is open. If `winapp ui` can't find one, open it first:

- Collapsed toolbar: `winapp ui invoke DevToolsToolbarExpand -a <app>`.
- **⋯** menu: `winapp ui invoke DevToolsToolbarMore -a <app>`.
- Comments menu: `winapp ui invoke DevToolsToolbarComments -a <app> --action expand`. A plain
  `invoke` turns on **Comments** mode instead of opening the menu.
- Hidden toolbar (after **Hide toolbar**): press **Ctrl+Shift+F12**, or run
  `winapp devtools call Overlay.show -a <app>`.

### DevTools in other UI Automation tools

While DevTools is attached, its toolbar is part of your app's UI Automation tree. Only
`winapp ui` leaves it out. Accessibility Insights, Narrator, FlaUI, Appium and WinAppDriver
all see it, so a UI test that counts buttons or walks the whole tree can find extra
elements. For your own UI tests, launch the app without DevTools:

```powershell
winapp run . --devtools off             # one run
winapp config set run.devtools off      # every run for your user account
```

DevTools already stays off in CI (when `CI` is set). Otherwise, skip the `DevToolsOverlay`
pane and any element whose AutomationId starts with `DevToolsToolbar`, `DevToolsMenu` or
`DevToolsCommentsMenu` (the toolbar's open menus are separate popups outside that pane).
DevTools is added when `winapp run` or `dotnet run` launches your app. It isn't part of
your app's package, so the apps you ship never contain it.

## Review comments with an agent

```powershell
winapp devtools comments list
winapp devtools comments get cmt_example
winapp devtools comments update cmt_example --status resolved --note "Updated the label"
```

`list` shows open comments (`--all` adds resolved, stale and dismissed ones; `--json`
includes every status). It reads the project's comment store, so the app doesn't need
to be running. `get` shows the captured declaration and where it matches your source
now, and for a live element, its style and brushes with their resource keys, so a
request like "make this warmer" leads to the resource to change.

A match is confirmed when the declaration or `x:Name` matches exactly one place,
including after lines move. Otherwise `get` lists ranked candidates: confirm the
intended one before editing. A comment marked **Not linked to source** (`weak` and
`requiresConfirmation` in `--json`) has no source location; search the project for its
`x:Name`, AutomationId or text. A comment on a Reactor element is anchored to its C# call
site; see [Comments on Reactor code](devtools-reactor.md#leave-comments-on-reactor-code).

The agent should verify the location, make the change, and resolve the comment after
checking the result. If the element can't be confirmed, mark it stale instead of
guessing:

```powershell
winapp devtools comments update cmt_example --status stale --note "Element moved"
```

Every change to a comment refreshes the markers in your running DevTools apps.

## Find and inspect an element

```powershell
winapp devtools inspect
winapp devtools search Save
winapp devtools get-property SaveButton Content
winapp devtools get-source SaveButton
winapp devtools diagnose-binding SaveButton Content
winapp devtools set-property SaveButton Width 200
```

Copy the selector printed in brackets, such as `button-savebutton-a1b2c3d4e5`,
or a number like `42`, into another command.

You can also type an `x:Name` or AutomationId (the same one `winapp ui` uses).
If it matches more than one element across those two identities, the command
fails and lists selectors to use instead. When more than one app has DevTools,
add `-a <pid, name or title>`.

`winapp devtools get-property MyText FontSize` can show `26 [Default or inherited]`.
WinUI does not distinguish the default font size from an inherited one in this case.
The value is the effective font size; the label does not identify which parent supplied it.
In JSON, `source` carries this label while `valueSource` remains the runtime's `Default`.

`inspect` and `search` show where each element is declared, such as
`MainWindow.xaml:37`, when DevTools can confirm it against your source. They show your
own XAML and Reactor code; add `--all` for framework and control-template elements. `search` matches
text, type, `x:Name`, AutomationId and file. To filter by property, use `--of-type`
and `--with`:

```powershell
winapp devtools search --of-type TextBlock --with 'FontSize>=20' --fields 'Text,FontSize'
```

The default `inspect` view is built from the elements declared in your XAML, not the
whole live tree. Elements your code creates at runtime only appear with `--all`. For
example, if `DynamicPanel` is declared in XAML and its two Buttons are added in code:

```powershell
winapp devtools inspect DynamicPanel --depth 1 -a <pid> --json
winapp devtools inspect DynamicPanel --depth 1 --all -a <pid> --json
```

The first command can show no children and `childCount: 0`; the second includes the
Buttons. In a [Microsoft.UI.Reactor app](devtools-reactor.md), the default view shows the
elements your C# creates instead.

In `--json` output, `childCount` counts children in the view you asked for, so it can
differ between the default view and `--all`. `hiddenByFilter` counts only elements
hidden by the text filter; it does not count elements left out of the XAML-only view.

`set-property` reports the value before and after. Changes are live only: they don't
edit your source and are gone when the app restarts. Setting a bound property replaces
its binding until you restart the app; the output warns you. `diagnose-binding` shows
what a binding resolves to; add `--json` for every observation.

To use a resource instead of a fixed value, pass it the way you would write it in
XAML, or pass the key with `--resource theme|static`:

```powershell
winapp devtools set-property SaveButton Background '{ThemeResource AccentFillColorDefaultBrush}'
winapp devtools set-property SaveButton Style AccentButtonStyle --resource static
```

A `{ThemeResource}` value follows light and dark theme changes. Both `get-property`
and the inspector show the resource kind and key assigned from either tool, for example
`Foreground: #E4000000 [DevTools ThemeResource TextFillColorPrimaryBrush]`. If the key isn't found
from the element, its parents or the app, nothing is written and the command fails
with `resource-not-found`. To write text such as `{ThemeResource X}` literally, add
`--type`. To change the reference permanently, edit the XAML and rebuild the app.

If DevTools cannot safely restore the previous reference after a rejected assignment,
the command stops with `unsafe-resource-write` without changing the app. This can
happen when the property has a binding or a resource reference that DevTools cannot
rebuild. Plain values set by app code or Windows do not need a XAML attribute to be
restored. To accept the risk explicitly:

```powershell
winapp devtools set-property SaveButton Background AccentFillColorDefaultBrush --resource theme --force
```

`--force` applies only to resource assignments, including query-targeted writes.
A rejected forced write may restore the visible value but lose its binding or
future theme updates. Restart the app to recover its original references.

In the inspector, choose **ThemeResource** or **StaticResource** in the property's
kind list to try a resource on the running app. Type a key, such as `BBAccentBrush`;
suggestions include compatible resources from the selected element, its parents,
and the app, including merged and active-theme dictionaries. Choose a suggestion
or finish typing, then press Enter to apply it. If the key cannot be applied, the
error appears beneath the field and says whether the previous value was restored.
Correct the key or resource type and try again. If a previous value could not be
restored, set the property again. You can still type a key when suggestions are
unavailable or incomplete.

To try a regular binding in the inspector, choose **Binding**, enter a path such as
`Title`, choose its mode, then select **Replace entire binding**. The editor uses
the installed binding's path when you return to the element. Replacing an `x:Bind`
(a binding compiled into app code) is temporary: generated updates can overwrite
the replacement.

After a live edit overrides a binding, use **Restore binding** to reattach the
captured regular binding. For compiled bindings, Restore asks before reapplying
**all compiled bindings on the same owner**, such as the page. This can overwrite
other live edits. Select **Re-apply all compiled bindings** to continue, or
**Cancel** to leave the bindings unchanged. Neither action undoes source-model
changes or edits your XAML.

DevTools hides passwords: it shows them as `<redacted>` and refuses to set them. It hides:

- a property whose name ends in `Password`, and in a [Reactor app](devtools-reactor.md) a
  prop, hook or context with such a name
- in a Reactor app and in binding diagnoses, a value whose type has a public field or property
  whose name ends in `Password`, such as `record Login(string User, string Password)` or a
  `List<Login>`, and a record value that prints such a member
  (`AppState { Auth = SignedIn { User = ada, Password = … } }`)
- in a Reactor app, a hook your C# passes directly to a `PasswordBox`, or as an argument
  named like a password (`SecretField(password: pwd)`)
- in source previews and comments, password values in your XAML and the text values on a
  line of C# that mentions a password

A password passed through your own wrapper component by position is shown. For example,
with `SecretField(pwd, setPwd)`, where `SecretField` renders a `PasswordBox`, `get-state`
shows `pwd`'s value unless the variable's name ends in `Password`.

For a terminal you keep using, launch with `winapp run . --detach`: it prints the PID
and the next command. For scripts, add `--json`; see
[JSON output](devtools-advanced.md#json-output).

## Keep DevTools attached while you edit

```powershell
winapp run . --watch
```

`--watch` runs your project under `dotnet watch`. Edits that .NET Hot Reload can apply
change the running app, and DevTools stays attached. When an edit needs a restart,
`dotnet watch` rebuilds and relaunches the app, and DevTools attaches to the new
process in the same mode (`on` or `headless`):

```text
✅ The app restarted (PID 27376); DevTools attached again.
```

This works for unpackaged projects with the .NET 8 SDK or later, and for packaged
projects with the .NET 9 SDK or later. A packaged app is
registered again and relaunched with its package identity on each restart, so it keeps
its DevTools and Hot Reload connection; this needs the app's execution alias to be
enabled, as `winapp run` with DevTools already does. `dotnet watch` doesn't watch `.xaml`
files by default, so after editing XAML, save a C# file or press Ctrl+R in the
terminal to restart.

Press Ctrl+C to stop `dotnet watch` and the app. `--watch` needs DevTools on (the default for a
WinUI project) or `--devtools headless`, and can't be combined with `--devtools off`,
`--detach`, `--json`, `--debug-output`, `--no-build`, `--aot`, `--clean`,
`--unregister-on-exit` or `--on sandbox`.

To pass arguments to your app, put them after `--`:

```powershell
winapp run . --watch -- --my-flag value
```

## When something fails

| What you see | What to do |
|---|---|
| `DevTools unavailable: …` on a default run | The app ran without DevTools; the line says why. Fix the cause, or pass `--devtools on` to make it an error. |
| The app is already running and couldn't be closed | Close it and run again, or [attach to its PID](devtools-advanced.md#attach-to-an-app-that-is-already-running). |
| The toolbar doesn't appear, or reports a missing XAML resource | Merge `XamlControlsResources` into your app's resources (standard templates do); until then use `--devtools headless`. See [visual UI prerequisites](devtools-advanced.md#visual-ui-prerequisites). |
| Launch fails on the execution alias | Turn the app's entry on in **Settings > Apps > Advanced app settings > App execution aliases**. |
| DevTools can't launch the app through its alias | The alias starts a launcher. Start the app through it and attach; see [an app whose alias starts a launcher](devtools-advanced.md#an-app-whose-alias-starts-a-launcher). |
| The DevTools engine is missing | Reinstall winapp; keep its files together. |
| Access denied when attaching | Run winapp as the app's user, at the same or higher integrity. |

More cases are in [Advanced DevTools](devtools-advanced.md#troubleshooting).
