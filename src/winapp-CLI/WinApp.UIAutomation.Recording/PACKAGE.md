# Microsoft.Windows.SDK.BuildTools.WinApp.UIAutomation.Recording

Record a Windows app window — or one element's region — to an H.264 MP4, with optional timestamped
JPEG frames for evidence. This is the recording engine behind `winapp ui record`.

> **This package does not coordinate with other automation on the desktop.** The `winapp` CLI layers
> cooperative desktop turns on top of this engine — holding the desktop while a recording starts, and
> for the whole recording when the host falls back to PrintWindow capture. That arbitration lives in
> the CLI, not here. Code calling these APIs directly does not participate in it: it is outside that
> guarantee and is responsible for serializing itself against any other automation running at the
> same time, or for running on a desktop nothing else is driving. This matters most for
> `RecordOptions.CaptureScreen`, where anything another workflow does lands in the video.

```console
dotnet add package Microsoft.Windows.SDK.BuildTools.WinApp.UIAutomation.Recording
dotnet add package Microsoft.Extensions.DependencyInjection
dotnet add package Microsoft.Extensions.Logging
```

```csharp
using Microsoft.Windows.SDK.BuildTools.WinApp.UIAutomation;
using Microsoft.Windows.SDK.BuildTools.WinApp.UIAutomation.Recording;
using Microsoft.Extensions.DependencyInjection;

var services = new ServiceCollection()
    .AddLogging()
    .AddWinAppUiAutomation()
    .AddWinAppUiRecording()
    .BuildServiceProvider();

var resolver = services.GetRequiredService<IUiTargetResolver>();
var recorder = services.GetRequiredService<IUiRecordingService>();

var target = await resolver.ResolveAsync("notepad", hwnd: null, CancellationToken.None);

var result = await recorder.RecordAsync(target, elementId: null, new RecordOptions
{
    OutputPath = "session.mp4",
    DurationSec = 10,
    Fps = 10,
    MaxEdge = 1280,
}, CancellationToken.None);

Console.WriteLine($"{result.Frames} frames, {result.Width}x{result.Height}, mode {result.Mode}");
```

## Why this is a separate package

Recording needs SkiaSharp for frame scaling and JPEG output, whose native binary adds roughly 13 MB
per architecture. Splitting it out keeps
`Microsoft.Windows.SDK.BuildTools.WinApp.UIAutomation` small for the many projects that only need to
inspect and drive UI. Reference this package only when you actually want video.

## Capture modes

`RecordAsync` picks a capture path and reports it as `RecordCaptureResult.Mode`:

- **`wgc`** — Windows Graphics Capture. The default, and the only one that reliably captures
  occluded or GPU-composited windows. Menus, flyouts and tooltips the window owns are drawn in
  place. When one reaches past the window's edge, `RecordOptions.Padding` decides what happens:
  `null` (default) records it in full and, once recording ends, joins and re-encodes the video once at
  the window plus those popups; a number keeps a fixed border; `0` records only the window.
  `RecordOptions.BackgroundColor` colors the border.
- **`printwindow`** — GDI fallback when Graphics Capture is unavailable.
- **`screen`** — screen-DC capture, used when you set `RecordOptions.CaptureScreen`. This is the
  only mode that includes overlays from other processes, and it captures whatever is
  on screen — including other windows on top.

Set `RecordOptions.FramesDirectory` to also write a frame bundle: numbered JPEGs, a `frames.ndjson`
index, and a `manifest.json` describing the run.

Set `RecordOptions.Cursor` to draw the mouse pointer into every frame, in any capture mode, with a
short ring at each click. Set `RecordOptions.ClickHighlight` to `false` to keep the pointer without
rings. With a frame bundle, each `frames.ndjson` line also carries `cursor` and `clicks`.

Set `RecordOptions.Audio` to add an AAC track to the same MP4: `RecordAudioMode.App` records the
target process tree (Windows 10 build 20348 or later), and `RecordAudioMode.System` records
everything the default playback device plays. `RecordCaptureResult.Audio` describes the track. When
the sound can't be captured, recording throws `RecordAudioUnavailableException` before any file is
written.

## Whole-desktop recording

Call `IUiRecordingService.RecordDesktopAsync(options, cancellationToken)` to record the calling
process's entire virtual desktop without activating or restoring any window. Leave the
window-specific `CaptureScreen` option false. The mode is `screen`; the caller
must be per-monitor DPI aware and attached to the current interactive input desktop.

The result's `Coordinates` and the frame manifest's `coordinates` map both MP4 and JPEG pixels
back to screen input coordinates. They include the source origin, scaling and encoder padding;
use `CaptureCoordinates.ToScreenPoint` for individual image points. A display-bounds change ends
the recording with `display_changed`; loss of the input desktop ends it with `capture_unavailable`.
Both finalize already captured evidence and mark the frame manifest partial. Cancellation after
capture starts finalizes with `cancelled`.

## Requirements

Windows 10 version 2004 (build 19041) or later, and a target framework of
`net10.0-windows10.0.19041.0`. Both Graphics Capture and the Media Foundation H.264 encoder need the
Windows 10 SDK projection, so this package does not offer a leaner target.
