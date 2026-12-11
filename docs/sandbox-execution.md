<!-- mslearn: true -->
<!-- ms.topic: concept-article -->
<!-- description: Run, debug, and UI-automate Windows applications inside a persistent Windows Sandbox using the winapp CLI --on sandbox option. -->
# Windows Sandbox execution

Build on your machine, then run and automate the app in Windows Sandbox:

```powershell
winapp run . --on sandbox --detach
winapp ui inspect --on sandbox -a MyApp
winapp ui invoke --on sandbox SubmitButton -a MyApp
```

Replace `MyApp` with your app name or the guest PID printed by `run`. `--detach` returns
after launch so the next command can inspect the app; without it, `run` waits for the
app to exit. The Sandbox stays running between commands and rebuilds until it is ended; see
[Removing an app and ending the Sandbox](#removing-an-app-and-ending-the-sandbox).

`winapp ui inspect --on sandbox --help` shows command help without starting or
preparing Windows Sandbox.

For WinUI XAML inspection, managed binding diagnostics and persistent host-backed
comments, see [DevTools inside Sandbox](guides/devtools-advanced.md#inspect-inside-windows-sandbox).
This runs the overlay in the guest and uses qualified DevTools app selectors,
not the UI Automation selectors above.

## Before you start

- Use Windows 11 24H2 or newer on a supported edition, with hardware virtualization enabled.
- Guest winapp supports x64 and Arm64. An x86 app requires guest support for running it
  and matching x86 dependencies; an x64 runtime does not satisfy an x86 app.
- Keep the host session unlocked for real input and screen capture.

Enable **Windows Sandbox** in **Turn Windows features on or off**, or run this from an
administrator terminal:

```powershell
dism.exe /Online /Enable-Feature /FeatureName:Containers-DisposableClientVM /All /NoRestart
```

Save your work and restart Windows when ready. Then open Windows Sandbox from the Start
menu and finish any client installation or update. winapp does not enable the feature,
install the client, request elevation, or restart Windows. If prerequisites are missing,
it stops with setup instructions; an observed pending Windows restart is reported separately.

To check these prerequisites without starting a Sandbox, run
`winapp target snapshot sandbox`. See [Inspecting the Sandbox](#inspecting-the-sandbox).

A cold connection or reconnect can briefly take focus. Once connected, winapp puts
the Sandbox window behind the window you were using, without activating it; switch to
**Windows Sandbox** in the taskbar to watch the guest. The window always opens on your
desktop, even when an agent tool runs winapp on a hidden desktop of its own. If a
command that shows the app or sends input finds the Sandbox running with no window on
your desktop, it opens one first. When winapp started the Sandbox,
closing that window ends it, just like a Sandbox opened from Start: Windows first asks you
to confirm, because everything in it is discarded. A window that shows "The connection to
the Windows Sandbox environment was lost" can end the Sandbox without asking when you close
it, so leave it open while you still need the Sandbox. The next `--on sandbox` command starts a
fresh one. A Sandbox started with `wsb start` keeps running when its window is closed. See
[Removing an app and ending the Sandbox](#removing-an-app-and-ending-the-sandbox).

> [!IMPORTANT]
> **Builds still run on your machine.** Project evaluation, restore, and compilation are
> not isolated. `--on sandbox` does not make an untrusted project safe to build.
>
> **One Sandbox is one shared environment.** Apps and workflows inside it share the user,
> desktop, registry, packages, runtimes, and network access. They can observe or interfere
> with each other. Use separate machines for mutually untrusted workflows.

Windows permits one Sandbox at a time. winapp reuses a running instance, including one
you opened yourself. Preparing it adds winapp's shared bootstrap folders, guest agent,
Developer Mode, and an inbound firewall rule. winapp does not stop an adopted instance
or remove unrelated apps. There is **no silent host fallback**: a command requesting
Sandbox runs there or fails.

### Using only a Sandbox you started

If your script starts its own Sandbox, pass its ID so winapp uses that instance or fails:

```powershell
$id = [guid]::NewGuid().ToString()
wsb start --id $id
winapp run . --on sandbox --expect-sandbox $id
```

With `--expect-sandbox`, winapp never starts a Sandbox or takes over a different one.
The command fails with `sandbox_instance_mismatch` if the expected Sandbox isn't running
or another Sandbox is running. An ID allows winapp to prepare that exact guest. If the
guest agent stops answering, winapp may repair it without changing existing package
ownership. `target snapshot` remains read-only and reports `attached: false` when the
agent is unavailable.

Pass only the provider GUID from `wsb list`, not `ExecutionTarget.Epoch`. This checks
the Sandbox ID only: use a new GUID for each `wsb start`. Restarting a guest under the
same GUID is not detected. This option does not provide owned-session creation or
boot-identity guarantees.

`--expect-sandbox` works with `run`, `unregister`, `ui`, `devtools`, and `target` commands. To apply it
to every command in a script, set `WINAPP_EXPECT_SANDBOX` to the same value. The option
overrides the environment variable without changing it or exporting the flag to child
processes. Invalid IDs are rejected before host builds or Sandbox prerequisite checks.

## Running and rebuilding

```powershell
winapp run .\MyApp.csproj --on sandbox --detach --json
winapp run .\publish --on sandbox --detach
winapp run . --on sandbox --clean --detach
```

To run copies of a packaged app from different worktrees in the same Sandbox, add
`--unique-identity`: `winapp run . --unique-identity --on sandbox --detach`. See
[unique identity for parallel checkouts](usage.md#unique-identity-for-parallel-checkouts).

Build options such as `--configuration`, `--arch`, `--framework`, `--property`,
`--no-build`, and `--no-restore` apply on the host. Registration, launch, and debugging
happen in the guest; the app is not registered on your machine.

| Option | Effect in Sandbox |
|---|---|
| `--detach` | Return after launch rather than wait for exit |
| `--no-launch` | Deploy and register without launching |
| `--clean` | Reinstall this deployment and clear its application data |
| `--unregister-on-exit` | Remove this package registration after the app exits |
| `--with-alias` | Launch its guest execution alias with forwarded streams |
| `--debug-output` | Stream guest debug output; **packaged apps only** |

Unpackaged apps launch their executable from the deployed folder. They have no package
to register. `--debug-output` is rejected for unpackaged Sandbox runs.

Rerunning transfers changed files and removes files deleted from the build output.
Application data is preserved unless you request `--clean`. An incomplete deployment
does not launch; retrying rebuilds its guest copy. If build files change while winapp is
preparing them, finish the build and retry.


Preparation reports separate steps on stderr: starting Sandbox when needed, copying
the guest-agent files, configuring its firewall rule, and starting the agent.
Attaching to a running Sandbox also reports checking sign-in. `target push` and
`target pull` announce when file transfer starts.
Warm UI commands report only their result, without repeating preparation messages.
Connection recovery still reports progress. Use `--verbose` for connection timings
and diagnostic details; `--quiet` and `--json` suppress progress.
JSON runs include a guest process ID and target scope:

```json
{
  "ProcessId": 4212,
  "Sandbox": true,
  "ProcessScope": "sandbox",
  "UiTargetArgs": "--on sandbox -a 4212",
  "ExecutionTarget": {
    "Kind": "sandbox",
    "Id": "default",
    "Architecture": "arm64",
    "Epoch": "..."
  }
}
```

These are additional fields in the run result, not a separate document. Copy the whole
`UiTargetArgs` value when inspecting the app: `winapp ui inspect --on sandbox -a 4212`.
Rediscover PIDs and window handles after the Sandbox is recreated; they belong to that
Sandbox generation, not the host or a future guest.

### Detached apps and the agent's lifetime

A detached **unpackaged** app ends if the guest agent stops, including during agent repair.
If it disappears between commands, rerun with `--detach` and rediscover its UI target.
Waiting for the app rather than detaching lets you observe its exit; it does not make the
app survive agent loss. Packaged apps use Windows activation rather than the agent's
process lifetime. Closing or restarting the Sandbox ends all apps inside it.

### Shared runtimes

winapp checks the app's package dependencies, Windows App SDK requirements, and
`*.runtimeconfig.json` before launch. It uses host caches or downloads needed payloads,
then installs missing supported runtimes **in the guest**, not on your machine.

Package requirements include publisher, version, and architecture. Shared .NET runtime
selection honors the application's configured roll-forward policy and architecture;
do not assume any newer runtime in the same major version will work.

If a framework, runtime configuration, or dependency cannot be supported, the command
fails explicitly before launch and identifies the requirement. Follow that error's
action. Where supported by your project, publishing self-contained removes the need
for the corresponding shared runtime; it does not remove unrelated package dependencies.

## Automating the UI

```powershell
winapp ui list-windows --on sandbox
winapp ui inspect --on sandbox -a MyApp
winapp ui invoke --on sandbox SubmitButton -a MyApp
winapp ui screenshot --on sandbox -a MyApp -o .\result.png
```

Every `ui` verb accepts `--on sandbox`. App names, PIDs, window handles, and selectors
are resolved inside the guest. Use `-a/--app` or `-w/--window` for app-targeted commands;
winapp does not guess the last app launched. Omitting `--on sandbox` selects your host
desktop instead.

Real input and recording require a **connected, nonminimized Sandbox client**. Read-only
inspection can still work when input cannot. winapp restores a minimized Sandbox window
behind your current window, without activating it.
If input is unavailable after reconnecting, the command fails rather than claiming
it delivered input. Wait until the Sandbox window shows the Windows desktop, then retry.
If no Sandbox window is open on your desktop, retry the command: winapp reopens the window
on your desktop first.

Use `winapp target snapshot sandbox --json` to check desktop readiness without starting
or reconnecting the Sandbox. Recognized terminal-error windows do not count as remote
desktops. If winapp cannot verify the selected desktop because it is still connecting
or cannot be inspected, readiness remains unavailable; wait and retry. Multiple remote desktops can still be
ambiguous. Snapshot does not close windows or resolve their errors for you.

See [UI automation](ui-automation.md) for selectors, input methods, and assertions.

### Coordinating UI workflows in the Sandbox

Use one `WINAPP_UI_WORKFLOW_ID` for cooperating commands, and a different value for
each independent workflow. Set it on **every invocation**, especially when your agent
starts a fresh shell for each tool call. winapp forwards a hashed, Sandbox-generation
specific identity; the raw host value is not sent to the guest.

For example, record and interact in two terminals using the same value. Choose a new
value for each new workflow.

Terminal 1:

```powershell
$env:WINAPP_UI_WORKFLOW_ID = 'myapp-checkout-01'
winapp ui record --on sandbox -a MyApp --duration-sec 20 --frames -o .\checkout.mp4
```

Terminal 2, while the recording is running:

```powershell
$env:WINAPP_UI_WORKFLOW_ID = 'myapp-checkout-01'
winapp ui invoke --on sandbox SubmitButton -a MyApp
$env:WINAPP_UI_WORKFLOW_ID = 'myapp-checkout-01'
winapp ui inspect --on sandbox -a MyApp
```

Once **both** the recording and actions have finished:

```powershell
$env:WINAPP_UI_WORKFLOW_ID = 'myapp-checkout-01'
winapp ui yield --on sandbox
```

A named workflow retains its UI turn for four seconds after its last command; `yield`
releases it immediately. Without an ID, each command releases its turn on completion,
and a recording releases its turn once it starts, so other commands can run while it
records and may appear in the video. A recording with an ID holds the turn until it ends.
Read-only inspection does not wait. Host and guest UI turns are separate.

After a pause, inspect again and reopen any menu or dialog you need: another workflow
may have used the guest desktop. Cooperative turns do not isolate apps from each other.

## Screenshots and recordings

Use `ui` capture for an app's window, or `target` capture for the **whole native guest
desktop**, including the shell and installer dialogs:

```powershell
winapp ui record --on sandbox -a MyApp --duration-sec 10 --frames -o .\app.mp4
winapp target screenshot sandbox -o .\sandbox.png
winapp target record sandbox --duration-sec 20 --frames -o .\sandbox.mp4
```

Outputs land on the **host**, including when you omit `-o`. Screenshots default to
`screenshot.png`; recordings use `recording-<timestamp>-<guid>.mp4`.
`ui record --on sandbox` records only the window (`--padding 0`), so menus that reach past its
edge are cut off. Pass `--padding auto` to include them; a long recording stopped with Ctrl+C
can then be cut short, because a menu adds a few seconds of processing per minute after stop,
and Sandbox gives a stopped recording only 5 seconds to finish. Use `--duration-sec` with it.
For recordings, `--frames` also delivers the `<output-name>.frames` directory containing
JPEGs, `frames.ndjson`, and `manifest.json`. Results report host paths. Target recordings
run in the guest; their host files become available after recording finishes and delivery completes.

`target screenshot` waits for the guest's UI turn without activating any window.
It excludes the host Sandbox window's title bar and borders. Its PNG is
unscaled: with guest screen origin `(0,0)`, image coordinates are directly usable by
coordinate-input verbs such as `ui drag` or `ui touch --at`, with `--on sandbox`.
Add the reported origin for a desktop with a negative origin.
Use `--json` to read `coordinates.sourceBounds` and `coordinates.contentRect`; both use
physical pixels and exclusive right/bottom edges.

Target recordings report the same fields in JSON and the frame manifest. MP4 and JPEG
frames share the mapping, including `--max-edge` scaling and encoder padding. To map
image pixel `(x,y)`, first reject points outside `contentRect`, then compute each source
coordinate as `sourceStart + floor((pixel - contentStart + 0.5) * sourceSize / contentSize)`.
Downscaling loses precision; use a native PNG when exact coordinates matter. A change
to the guest desktop's bounds stops the recording with `display_changed`, preserving
only frames from before the change and marking the frame manifest partial.

An existing MP4 or paired `.frames` directory is rejected by default. Use a new path, or pass
`--overwrite` to replace them after the new take finishes. Previous frame bundles are
retained as `<output-name>.frames.previous-<id>`, including when the replacement omits
`--frames`. A failed capture leaves the old recording intact.

To hear Narrator (or anything else the Sandbox plays) alongside the video, add `--audio`.
In the Sandbox it records the Sandbox's own sound, never your PC's:

```powershell
winapp target record sandbox --audio --duration-sec 20 -o .\narrator.mp4
winapp ui record --on sandbox -a MyApp --audio --duration-sec 20 -o .\app.mp4
```

Start Narrator from the Sandbox desktop itself (for example Ctrl+Win+Enter). Narrator
started through `winapp target exec` stops when that command ends. See
[Recording sound](ui-automation.md#recording-sound) for the result fields.

Prefer a positive `--duration-sec` for scripts and agents. The npm `uiRecord` and
`targetRecord` helpers require `durationSec`; their abort signal cancels forcefully,
not as a graceful stop. See [`ui record`](ui-automation.md#record) for supported values.
Without a CLI duration, recording waits for a stop signal.

Ctrl+C after capture starts can finalize and return a recording successfully with
`stopReason: cancelled`. Other interruptions can preserve useful video or frames. Read `stopReason`,
`partialOutput`, and `recoveryHint` when present, and use the reported evidence paths
rather than assuming a normal completion. If the whole-desktop capture becomes
unavailable during a take, it stops with `capture_unavailable` rather than continuing
to capture an unavailable desktop. It does not bring the Sandbox to the foreground to rescue a
frame. Capture can fail before any usable evidence is available.

For a failed guest recording, recovered evidence is placed in a unique
`<output>.partial-<id>` directory on the host. If delivery fails, received files remain
under the reported recovery path, such as `<output>.recovery-<id>`, and guest originals
are retained. Keep the Sandbox running and follow the error's recovery action before
retrying or closing it. A preserved partial file is not necessarily a playable video.

Screenshots and video may contain sensitive information. Handle the frame directory
with the same care as the MP4. See [`ui record`](ui-automation.md#record) for recording
options and result fields.

## Inspecting the Sandbox

```powershell
winapp target snapshot sandbox
winapp target snapshot sandbox --json
```

This reports readiness, current deployments, and guest windows without creating a VM,
reconnecting the client, or repairing the agent. With no Sandbox running, it reports
that fact and exits successfully. To start one, use `winapp run . --on sandbox --detach`.

The report begins with host prerequisites: Windows version, the Windows Sandbox
feature, the Sandbox client, the `wsb` command, and any pending Windows restart. Each
check is `passed`, `failed`, or `not checked`; a failed check includes the fix to apply.
These checks never install anything, request elevation, or restart Windows. In
`--json` output they appear under `host`, which also appears in the error output
when inspection fails.

The report distinguishes what the guest supports from what the current client can do;
a minimized client can prevent input or capture even when the guest supports both.
Use the guest window list for UI PIDs, not a deployment's tracked launcher process.
The JSON `workRoot` field (shown as `Work root` in text output) is the absolute base
for relative file-transfer paths, normally `C:\WinApp\work`. It is separate from
`capabilities.managedRoot`, normally `C:\WinApp`, and is omitted when the guest
does not report its managed root.
If several client windows prevent an unambiguous capture, the error lists candidates;
decide which to close before retrying.

## Running commands and copying files

```powershell
winapp target exec sandbox -- dotnet --info
$copy = winapp target push sandbox .\setup.ps1 Setup\setup.ps1 --json | ConvertFrom-Json
winapp target exec sandbox --cwd (Split-Path -Parent $copy.targetPath) -- powershell -ExecutionPolicy Bypass -File .\setup.ps1
winapp target pull sandbox Results .\results
```

Use `target exec` for setup and diagnostics. It runs as the guest user, forwards
standard streams, and returns the command's exit code. It is not a full interactive
terminal; console applications see redirected pipes. `--json` formats winapp errors,
not the child command's stdout.

For `push` and `pull`, **target paths are relative to the `workRoot` reported by
[`target snapshot`](#inspecting-the-sandbox)**. Absolute,
rooted, and UNC target paths are refused. A single file lands at exactly the destination
you name; a directory preserves its structure beneath that destination. Use the
resolved guest path printed after a push (JSON `targetPath`) to choose the next
command's `--cwd`; for a single file, use its parent directory. If the guest does
not report its managed root, push fails before copying; follow the error's update
guidance rather than assuming a default path.

Only run setup scripts you trust. The example uses process-scoped
`-ExecutionPolicy Bypass` because a fresh Sandbox normally refuses scripts under its
`Restricted` policy.

Transfers skip unchanged files and verify replacements before publishing them.
Symbolic links and junctions are not followed: deployment rejects them, while directory
copies skip linked entries. A directly named linked source or a destination path through
a link is refused. Copy the real files or directories instead.

## Removing an app and ending the Sandbox

```powershell
winapp unregister . --on sandbox
```

Pass the project or folder you passed to `run`, with or without `--unique-identity`, or a
manifest. This removes only the matching development package registered by winapp in the
current Sandbox: the input's `--unique-identity` registration if it has one, otherwise the
registration under the manifest's own name, which every checkout of the app shares.
An externally installed package is left alone, even if its identity matches.
`--force` is not supported with `--on`; it cannot bypass ownership checks.
A `.cs` input isn't supported with `--on`; pass its manifest instead. Unpackaged apps have no
package registration to remove.

To end the Sandbox, close its window and confirm. If winapp is using a Sandbox that was
started with `wsb start`, for example by another tool or by winapp 0.7.1 or earlier,
closing its window leaves it running. Manage any Sandbox with Windows Sandbox's own CLI:

```powershell
wsb list
wsb stop --id <id>
```

Ending a Sandbox discards the guest and its work. Save needed evidence first, and obtain the
user's consent before ending an instance they may be using. Later winapp commands
can create a fresh Sandbox; rediscover all app targets afterwards.

## Troubleshooting

Follow the error's `userAction`; an advisory `nextCommand` is a suggestion, not permission
to run it automatically. In automation, inspect the structured `error.code`.
Infrastructure failures may exit `70`, but an arbitrary application can also return
`70`; the numeric exit status alone does not distinguish them.

Recovery commands suggested by routed UI operations retain `--on <target>`, so
copying a suggestion keeps it on the same execution target.

| Error or symptom | What to do |
|---|---|
| `sandbox_unsupported` | Check Windows edition/version and firmware virtualization |
| `sandbox_setup_required` | Enable Windows Sandbox using the instructions above, then restart when ready |
| `sandbox_setup_requires_restart` | Windows reports a pending restart; save work and restart when ready, then retry |
| `sandbox_setup_incomplete` | Open Windows Sandbox from Start and finish client setup/update, then retry |
| `sandbox_unmanaged_instance`, `sandbox_target_ambiguous` | Inspect the reported instances/windows; do not stop unrelated work to resolve ambiguity |
| `sandbox_instance_mismatch` | The GUID from `--expect-sandbox` or `WINAPP_EXPECT_SANDBOX` isn't the only running Sandbox. Run `wsb list` and compare IDs before retrying; do not remove the expectation or stop unrelated work to make the command pass |
| `sandbox_input_not_ready`, `sandbox_no_interactive_session` | Restore the existing window, or wait until it shows the Windows desktop, then retry. If no Sandbox window is open, retry the command: winapp reopens the window on your desktop |
| `sandbox_agent_incompatible` | Follow the version error; upgrade the installed CLI using its installation method if requested. If it asks you to stop the Sandbox, save any work you need, then run `wsb stop --id <id>` (with consent) and retry; it works however the Sandbox was started |
| `sandbox_transport_failed` | Follow the error's `userAction`. If a folder share failed with `0x80070005`, Windows Sandbox (which shares folders as the SYSTEM account) can't read the reported folder; grant access, then retry: `icacls "<folder>" /grant "*S-1-5-18:(OI)(CI)F"` (`S-1-5-18` is SYSTEM) |
| `sandbox_agent_busy` | Wait for another command to finish, then retry |
| `sandbox_terminated`, `sandbox_target_stale`, `sandbox_stale_handle` | Rerun the app and rediscover guest PIDs/windows |
| `sandbox_state_unavailable` | Ensure `%USERPROFILE%\.winapp\state` is writable, or correct `WINAPP_TARGET_STATE_ROOT` if set |
| "Only one running instance of Windows Sandbox is allowed" when opening Windows Sandbox from Start | A Sandbox is already running, and Start cannot attach to it. Switch to **Windows Sandbox** in the taskbar. If it has no window, run a command that shows the app or sends input, such as `winapp run . --on sandbox`; winapp reopens the window on your desktop. Read-only commands such as `winapp ui list-windows --on sandbox` don't |
| `sandbox_deployment_dirty`, `sandbox_transfer_interrupted` | Retry the deployment or transfer |
| `sandbox_runtime_provision_failed` | Resolve the named dependency or unsupported runtime configuration; see [Shared runtimes](#shared-runtimes) |
| `sandbox_package_conflict`, `sandbox_provisioned_package_conflict` | Follow the package-specific action; do not remove unrelated or inbox packages |
| `sandbox_artifact_failed` | Check the reported output and client readiness; preserve any partial evidence |
| `target_invalid`, `target_invalid_arguments` | Correct the target or options shown in the error |

`winapp update` updates **project SDK dependencies**, not the installed CLI. It is not
a fix for host/guest CLI incompatibility.

### Share targets in the build 28000 Sandbox

The tested build 28000 Sandbox cannot enumerate Share targets. Test other app features
in Sandbox, but validate Share source-to-target flows outside it.

## See also

- [Command syntax](usage.md#target)
- [UI automation](ui-automation.md)
- [Debugging with package identity](debugging.md)
- [Security guidance](security.md)
