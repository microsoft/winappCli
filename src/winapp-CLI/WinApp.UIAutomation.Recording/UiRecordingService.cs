// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.ExceptionServices;
using Microsoft.Extensions.Logging;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Accessibility;

using Microsoft.Windows.SDK.BuildTools.WinApp.UIAutomation;

namespace Microsoft.Windows.SDK.BuildTools.WinApp.UIAutomation.Recording;

/// <summary>
/// Video recording: captures window/element frames at a fixed cadence and encodes
/// them incrementally to an H.264 MP4 via Media Foundation (<see cref="Mp4SinkWriterEncoder"/>).
/// </summary>
/// <remarks>
/// Capture and element resolution come from the UI Automation library through
/// <see cref="IUiAutomation"/> and <see cref="IWindowCapture"/>; this service owns only the
/// recording loop, encoding, and frame-artifact output, which is why they ship separately from
/// the base package.
/// </remarks>
internal sealed partial class UiRecordingService(
    IUiAutomation uiAutomation,
    IWindowCapture windowCapture,
    IUiSelectorParser selectorParser,
    ILogger<UiRecordingService> logger) : IUiRecordingService
{
    private readonly IUiAutomation _uiAutomation = uiAutomation;
    private readonly IWindowCapture _windowCapture = windowCapture;
    private readonly IUiSelectorParser _selectorParser = selectorParser;
    private readonly ILogger<UiRecordingService> _logger = logger;

    private static PointerRect ToPointerRect(RECT rect)
        => new(rect.left, rect.top, rect.right, rect.bottom);

    /// <summary>Whether a window is minimized, through the seam or from Windows.</summary>
    internal static Func<nint, bool> s_isWindowMinimized = static hwnd
        => global::Windows.Win32.PInvoke.IsIconic(new HWND(hwnd));

    /// <summary>Restores a minimized window, through the seam or from Windows.</summary>
    internal static Action<nint> s_restoreWindow = static hwnd
        => global::Windows.Win32.PInvoke.ShowWindow(
            new HWND(hwnd), global::Windows.Win32.UI.WindowsAndMessaging.SHOW_WINDOW_CMD.SW_RESTORE);

    /// <summary>Brings a window to the foreground, through the seam or from Windows.</summary>
    internal static Action<nint> s_bringToForeground = static hwnd
        => global::Windows.Win32.PInvoke.SetForegroundWindow(new HWND(hwnd));

    /// <summary>Restores the window seams to the behavior production uses.</summary>
    internal static void ResetWindowStateSeams()
    {
        s_isWindowMinimized = static hwnd
            => global::Windows.Win32.PInvoke.IsIconic(new HWND(hwnd));
        s_restoreWindow = static hwnd
            => global::Windows.Win32.PInvoke.ShowWindow(
                new HWND(hwnd), global::Windows.Win32.UI.WindowsAndMessaging.SHOW_WINDOW_CMD.SW_RESTORE);
        s_bringToForeground = static hwnd
            => global::Windows.Win32.PInvoke.SetForegroundWindow(new HWND(hwnd));
    }

    /// <remarks>
    /// Coverage ceiling (issue #630): deterministic tests cover the frame-loop orchestration through
    /// WGC/screen/PrintWindow seams. The remaining lines in this method are native window-state arms
    /// (minimized/zero-size HWNDs), popup retargeting against real top-level HWND ownership, WGC init
    /// fault arms, and cancellation timing races that require mutating real desktop windows or native
    /// WGC failures and are not safe to trigger on the shared coverage host.
    /// </remarks>
    private async Task<RecordCaptureResult> RecordCoreAsync(UiTarget? uiTarget, string? elementId, RecordOptions options, CancellationToken ct, Action<bool>? onRecordingStarted = null)
    {
        // Validate before touching a window or creating output. The CLI rejects these at the command
        // layer, but that guard does not travel with the package: a direct library caller passing
        // Fps = 0 divided by zero computing the frame interval, and a negative DurationSec recorded
        // without end.
        ArgumentOutOfRangeException.ThrowIfNegative(options.DurationSec, nameof(options.DurationSec));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.Fps, nameof(options.Fps));
        ArgumentOutOfRangeException.ThrowIfNegative(options.MaxEdge, nameof(options.MaxEdge));
        if (options.Padding is { } padding)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(padding, nameof(options.Padding));
            ArgumentOutOfRangeException.ThrowIfGreaterThan(padding, MaxPadding, nameof(options.Padding));
        }
        ct.ThrowIfCancellationRequested();

        // The encoder cannot go below 64 pixels, so a smaller cap does not shrink the video - it
        // produces a 64x64 one holding a few pixels of content, which is not what "at most this many
        // pixels" promises. Refuse instead of returning something misleading.
        if (options.MaxEdge > 0)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(options.MaxEdge, MfH264MinWidth, nameof(options.MaxEdge));
        }

        var desktopBounds = uiTarget is null ? _windowCapture.GetDesktopBounds() : (PointerRect?)null;
        nint rootHwnd = 0;
        HWND hwnd = default;
        RECT rect;

        if (uiTarget is not null)
        {
            _logger.LogDebug("Recording process {Pid} (duration={Dur}s, fps={Fps}, maxEdge={MaxEdge}, captureScreen={Screen})",
                uiTarget.ProcessId, options.DurationSec, options.Fps, options.MaxEdge, options.CaptureScreen);

            if (!_uiAutomation.TryResolveRootWindow(uiTarget, out rootHwnd, out var rootName))
            {
                throw new InvalidOperationException($"No UIA window found for {uiTarget.ProcessName} (PID {uiTarget.ProcessId}).");
            }

            if (rootName is not null)
            {
                uiTarget.WindowTitle = rootName;
            }

            if (rootHwnd == 0 && uiTarget.WindowHandle != 0)
            {
                rootHwnd = (nint)uiTarget.WindowHandle;
            }
            if (rootHwnd == 0)
            {
                throw new InvalidOperationException($"No native window handle for {uiTarget.ProcessName}. Is the window visible?");
            }

            hwnd = new HWND(rootHwnd);

            if (s_isWindowMinimized(rootHwnd))
            {
                s_restoreWindow(rootHwnd);
                await Task.Delay(300, ct).ConfigureAwait(false);
            }

            // Bring to foreground for screen-DC capture.
            if (options.CaptureScreen)
            {
                s_bringToForeground(rootHwnd);
                await Task.Delay(150, ct).ConfigureAwait(false);

                // SetForegroundWindow is advisory. If it was refused, every screen-DC frame would record
                // whichever window is really in front and the caller would get a perfectly playable MP4 of
                // the wrong app. Verify after the activation delay and before any frame is captured. Capture
                // safety, not coordination: it says nothing about who else may be driving the desktop.
                //
                // The capture predicate, not the injection one: a modal dialog the target owns is part of
                // its UI and is sitting on the pixels being recorded, which is the reason to record the
                // screen rather than the window. An unrelated foreground window is still refused, and a
                // refusal still produces no artifact.
                if (!ForegroundGuard.ForegroundIsCapturableFor((long)rootHwnd))
                {
                    throw new ForegroundLostException(
                        "The target window is not in the foreground, so a screen recording would capture " +
                        "whatever window is actually in front. Bring the window to the foreground and retry, " +
                        "or record the window directly instead of the screen.");
                }
            }

            global::Windows.Win32.PInvoke.GetWindowRect(hwnd, out rect);
            if (rect.right - rect.left <= 0 || rect.bottom - rect.top <= 0)
            {
                throw new InvalidOperationException("Window has zero size. Is it minimized?");
            }
        }
        else
        {
            var bounds = desktopBounds!.Value;
            rect = new RECT { left = bounds.Left, top = bounds.Top, right = bounds.Right, bottom = bounds.Bottom };
        }

        var useScreen = options.CaptureScreen || desktopBounds.HasValue;
        var useWgc = !useScreen && _windowCapture.IsFrameCaptureSupported;

        IFrameGrabber? grabber = null;
        RecordFrameArtifactCoordinator? frameOutput = null;
        RecordCursorOverlay? cursorOverlay = null;
        // Padded frames recorded once a popup reaches past the window, with automatic padding.
        IVideoEncoder? paddedEncoder = null;
        string? paddedPath = null;
        var wgcCaptureHwnd = rootHwnd;

        try
        {
            int srcWidth;
            int srcHeight;
            int captureOriginLeft;
            int captureOriginTop;
            // Where the window sits in each frame. Window frames have a fixed empty border around the window
            // that leaves room for its popups, so this can be non-zero; it never changes during a recording.
            (int X, int Y) initialWindowOrigin = (0, 0);
            PointerRect? windowInFrame = null;

            if (useWgc)
            {
                try
                {
                    // Whole-window recordings leave room around the window for popups, unless padding is 0.
                    var popupMargin = !string.IsNullOrEmpty(elementId) ? 0
                        : options.Padding ?? AutoPopupMargin;
                    grabber = popupMargin > 0
                        ? _windowCapture.StartFrameGrabber(rootHwnd, options.Fps, popupMargin, fixedMargin: options.Padding is not null)
                        : _windowCapture.StartFrameGrabber(rootHwnd, options.Fps);
                    var first = await grabber.GetFrameAsync(TimeSpan.FromSeconds(3), ct).ConfigureAwait(false)
                        ?? throw new InvalidOperationException("Timed out waiting for the first captured frame.");
                    srcWidth = first.Width;
                    srcHeight = first.Height;
                    windowInFrame = grabber.WindowBounds;
                    initialWindowOrigin = windowInFrame is { } w ? (w.Left, w.Top) : (0, 0);
                    var visibleRect = _uiAutomation.GetVisibleWindowBounds(rootHwnd, ToPointerRect(rect));
                    captureOriginLeft = visibleRect.Left - initialWindowOrigin.X;
                    captureOriginTop = visibleRect.Top - initialWindowOrigin.Y;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogDebug(ex, "WGC recorder init failed; throwing (no silent screen fallback without --capture-screen)");
                    grabber?.Dispose();
                    grabber = null;

                    // Screen capture requires explicit consent because it can include overlapping windows.
                    EnsureWgcFallbackConsented(ex, options.CaptureScreen, _logger);
                    useScreen = true;
                    useWgc = false;
                    initialWindowOrigin = (0, 0);
                    windowInFrame = null;
                    srcWidth = rect.right - rect.left;
                    srcHeight = rect.bottom - rect.top;
                    captureOriginLeft = rect.left;
                    captureOriginTop = rect.top;
                }
            }
            else
            {
                srcWidth = rect.right - rect.left;
                srcHeight = rect.bottom - rect.top;
                captureOriginLeft = rect.left;
                captureOriginTop = rect.top;
            }

            // Whole-window WGC dimensions can change while recording.
            var isWholeWindowWgc = useWgc && string.IsNullOrEmpty(elementId);

            // Determine the crop rectangle (in capture-space) for an element selector.
            var cropX = 0;
            var cropY = 0;
            var cropW = srcWidth;
            var cropH = srcHeight;
            if (uiTarget is not null && !string.IsNullOrEmpty(elementId))
            {
                // Use the canonical single-element resolution path (same as ui click/hover) so that:
                //   - An ambiguous plain-text selector (multiple matches) → structured error with slug
                //     suggestions, not a silent first-match recording.
                //   - Element not found → UiElementNotFoundException (element_not_found error code).
                //   - Popup/child-window searching and slug validation are preserved.
                // No selector (elementId == null) → whole-window recording (by design, unchanged).
                var selectorExpr = _selectorParser.Parse(elementId);
                var selectorElement = await _uiAutomation.FindSingleElementAsync(uiTarget, selectorExpr, ct).ConfigureAwait(false);
                if (selectorElement is null)
                {
                    throw new UiElementNotFoundException(elementId);
                }

                // Capture against the element's top-level window, including popups and dialogs.
                var captureTargetHwnd = ResolvePopupCaptureHwnd(
                    selectorElement.WindowHandle, (nint)hwnd,
                    ref captureOriginLeft, ref captureOriginTop,
                    ref srcWidth, ref srcHeight);

                // Main-tree elements inherit the session HWND, so confirm it from the UIA ancestor chain
                // and any windowed popup that hosts the element.
                if (captureTargetHwnd == (nint)hwnd)
                {
                    var derivedHwnd = DeriveElementCaptureHwnd(
                        (nint)hwnd,
                        ref captureOriginLeft, ref captureOriginTop,
                        ref srcWidth, ref srcHeight,
                        getElementTopLevelHwnd: () => _uiAutomation.ResolveElementTopLevelWindow(uiTarget, selectorElement));
                    if (derivedHwnd != (nint)hwnd)
                    {
                        captureTargetHwnd = derivedHwnd;
                        _logger.LogDebug(
                            "Selector '{Sel}' element is drawn in top-level window HWND 0x{Hwnd:X}; retargeting capture",
                            elementId, captureTargetHwnd);
                    }
                }

                if (captureTargetHwnd != (nint)hwnd)
                {
                    var popupHwnd = new global::Windows.Win32.Foundation.HWND(captureTargetHwnd);
                    _logger.LogDebug(
                        "Selector '{Sel}' resolved to popup window HWND 0x{Hwnd:X}; retargeting capture",
                        elementId, captureTargetHwnd);

                    if (useWgc)
                    {
                        // Restart the WGC grabber on the element's owning top-level window.
                        grabber?.Dispose();
                        grabber = null;
                        try
                        {
                            grabber = _windowCapture.StartFrameGrabber(captureTargetHwnd, options.Fps);
                            var retargetFirst = await grabber.GetFrameAsync(TimeSpan.FromSeconds(3), ct).ConfigureAwait(false)
                                ?? throw new InvalidOperationException("Timed out waiting for the first captured frame.");
                            wgcCaptureHwnd = captureTargetHwnd;
                            srcWidth = retargetFirst.Width;
                            srcHeight = retargetFirst.Height;
                            initialWindowOrigin = grabber.WindowBounds is { } w ? (w.Left, w.Top) : (0, 0);
                            global::Windows.Win32.PInvoke.GetWindowRect(popupHwnd, out var popupWinRect);
                            var visiblePopupRect = _uiAutomation.GetVisibleWindowBounds(
                                captureTargetHwnd, ToPointerRect(popupWinRect));
                            captureOriginLeft = visiblePopupRect.Left - initialWindowOrigin.X;
                            captureOriginTop = visiblePopupRect.Top - initialWindowOrigin.Y;
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException)
                        {
                            _logger.LogDebug(ex, "WGC retarget to popup HWND 0x{Hwnd:X} failed", captureTargetHwnd);
                            grabber?.Dispose();
                            grabber = null;
                            // If the user did not pass --capture-screen, EnsureWgcFallbackConsented throws
                            // (same privacy guard as for main-window WGC init failure).
                            // captureOriginLeft/Top/srcWidth/srcHeight already reflect the popup window rect
                            // (set by ResolvePopupCaptureHwnd), so any screen-DC fallback uses the right region.
                            EnsureWgcFallbackConsented(ex, options.CaptureScreen, _logger);
                            useScreen = true;
                            useWgc = false;
                            initialWindowOrigin = (0, 0);
                        }
                    }
                    else if (!useScreen)
                    {
                        // PrintWindow path: retarget the HWND to the popup window.
                        // captureOriginLeft/Top/srcWidth/srcHeight already updated by ResolvePopupCaptureHwnd.
                        hwnd = popupHwnd;
                    }
                    // For useScreen: captureOriginLeft/Top/srcWidth/srcHeight already updated; no further action.
                }

                // Reject elements outside the capture surface instead of recording a clamped edge.
                if (IsElementOffscreen(selectorElement.X, selectorElement.Y,
                    selectorElement.Width, selectorElement.Height,
                    captureOriginLeft, captureOriginTop, srcWidth, srcHeight))
                {
                    throw new UiElementOffscreenException(elementId!);
                }

                // Compute crop: element screen coords relative to the (possibly retargeted) capture origin.
                cropX = Math.Clamp((int)selectorElement.X - captureOriginLeft, 0, Math.Max(0, srcWidth - 1));
                cropY = Math.Clamp((int)selectorElement.Y - captureOriginTop, 0, Math.Max(0, srcHeight - 1));
                cropW = Math.Clamp((int)selectorElement.Width, 1, srcWidth - cropX);
                cropH = Math.Clamp((int)selectorElement.Height, 1, srcHeight - cropY);
            }

            var mode = useScreen ? "screen" : grabber?.RootCaptureBackend ?? "printwindow";
            // Whole-window frames can carry an empty border around the window for its popups.
            var padded = isWholeWindowWgc && windowInFrame is not null;
            // Automatic padding records the window as usual and, only once a popup reaches past the window,
            // also records the padded frames; the two are joined and trimmed to the used area at the end, where
            // --max-edge is applied. A fixed border is part of the final video, so --max-edge applies to it now.
            var autoPadding = padded && options.Padding is null;
            int? background = isWholeWindowWgc ? options.BackgroundColor : null;
            var (encoderW, encoderH, displayW, displayH) = padded
                ? ComputeEncodableTargetSize(cropW, cropH, autoPadding ? 0 : options.MaxEdge)
                : ComputeTargetSize(cropW, cropH, options.MaxEdge);
            var windowCrop = autoPadding
                ? PlanWindowCrop(MapToVideoExact(windowInFrame!.Value, cropW, cropH, encoderW, encoderH, displayW, displayH),
                    encoderW, encoderH, windowInFrame.Value.Right - windowInFrame.Value.Left,
                    windowInFrame.Value.Bottom - windowInFrame.Value.Top, options.MaxEdge)
                : null;
            var coordinates = desktopBounds is { } sourceBounds
                ? DescribeCoordinates(sourceBounds, encoderW, encoderH, displayW, displayH)
                : null;
            byte[]? initialDesktopFrame = null;
            if (desktopBounds is { } initialBounds)
            {
                initialDesktopFrame = _windowCapture.CaptureScreenPixels(
                    initialBounds.Left, initialBounds.Top, cropW, cropH,
                    encoderW, encoderH, displayW, displayH);
                if (_windowCapture.GetDesktopBounds() != initialBounds)
                {
                    throw new InvalidOperationException("The desktop display bounds changed while preparing capture.");
                }
                if (initialDesktopFrame.Length != checked(encoderW * encoderH * 4))
                {
                    throw new InvalidOperationException("Desktop capture returned an incomplete pixel buffer.");
                }
                ct.ThrowIfCancellationRequested();
            }
            var bitrate = VideoBitrate(windowCrop?.OutputWidth ?? encoderW, windowCrop?.OutputHeight ?? encoderH, options.Fps);

            // Last foreground check before any file exists. The earlier one ran right after the
            // activation delay; selector resolution between the two can take long enough for another
            // window to steal the foreground, and every screen-DC frame would then be of that window.
            // It deliberately sits above the encoder rather than next to the first frame read: creating
            // the encoder creates OutputPath, so refusing after that point would leave an empty MP4 and
            // break the "no artifact on refusal" contract the CLI states for foreground_not_target.
            //
            // Same capture predicate as the first check — the two must agree, or a modal dialog the
            // target owns would pass one and fail the other.
            if (options.CaptureScreen && !ForegroundGuard.ForegroundIsCapturableFor((long)rootHwnd))
            {
                throw new ForegroundLostException(
                    "The target window lost the foreground while the recording was being prepared, so a " +
                    "screen recording would capture whatever window is actually in front. Bring the " +
                    "window to the foreground and retry, or record the window directly instead of the screen.");
            }

            // Replacements are staged by RecordAsync; the encoder never clobbers its destination.
            // Audio opens first: a machine that can't record the requested sound fails before any
            // file exists, rather than producing a silent video.
            var audioSource = OpenAudioSource(options, uiTarget, rootHwnd);
            // With automatic padding this records just the window, which is the final video unless a popup
            // reaches past the window.
            var windowVideoW = windowCrop?.OutputWidth ?? encoderW;
            var windowVideoH = windowCrop?.OutputHeight ?? encoderH;
            IVideoEncoder createdEncoder;
            try
            {
                createdEncoder = audioSource is null
                    ? Mp4SinkWriterEncoder.s_createNoClobber(options.OutputPath, windowVideoW, windowVideoH, options.Fps, bitrate)
                    : Mp4SinkWriterEncoder.s_createNoClobberWithAudio(
                        options.OutputPath, windowVideoW, windowVideoH, options.Fps, bitrate, LoopbackAudioCapture.AudioFormat);
            }
            catch
            {
                audioSource?.Dispose();
                throw;
            }

            // Declared after the encoder so it is disposed first: its pump thread writes to the encoder.
            using var encoder = createdEncoder;
            using var audioTrack = audioSource is null
                ? null
                : new AudioTrackRecorder(audioSource, (IAudioSampleWriter)encoder, LoopbackAudioCapture.AudioFormat);
            paddedPath = Path.Join(Path.GetDirectoryName(Path.GetFullPath(options.OutputPath)), $".{Guid.NewGuid():N}.padded.mp4");
            int? paddedStartFrame = null;

            var frameDurationHns = 10_000_000L / options.Fps;
            var totalFrames = options.DurationSec > 0 ? (long)options.DurationSec * options.Fps : (long?)null;
            var frameIndex = 0;

            // With audio, a frame's slot on the timeline follows the clock; see AudioTimeline.NextVideoSlot.
            long lastSlot = -1;

            // How many frame slots the video spans so far.
            long TimelineFrames() => audioTrack is null ? frameIndex : lastSlot + 1;
            long lastEncodedVersion = -1;
            var startedSignaled = false;
            var targetClosed = false;
            var captureUnavailable = false;
            var displayChanged = false;
            RecordFrameArtifactResult? frameArtifacts = null;

            if (options.FramesDirectory is not null)
            {
                frameOutput = CreateRecordFrameArtifactCoordinator(new RecordFrameArtifactSetup
                {
                    Options = options,
                    EncoderWidth = encoderW,
                    EncoderHeight = encoderH,
                    WindowCrop = windowCrop,
                    Background = background ?? 0,
                    Coordinates = coordinates,
                });
            }

            if (options.Cursor)
            {
                cursorOverlay = new RecordCursorOverlay(
                    options.ClickHighlight,
                    trackClicks: options.ClickHighlight || options.FramesDirectory is not null,
                    _logger);
            }

            // Window capture follows the window if it moves, so the pointer is placed relative to
            // where the window is now. Screen capture records a fixed area.
            var pointerOriginHwnd = useScreen ? 0 : (useWgc ? wgcCaptureHwnd : (nint)hwnd);
            (int Left, int Top) CurrentCaptureOrigin()
            {
                if (pointerOriginHwnd == 0 || !_uiAutomation.TryGetWindowRect(pointerOriginHwnd, out var windowRect))
                {
                    return (captureOriginLeft, captureOriginTop);
                }
                if (!useWgc)
                {
                    return (windowRect.Left, windowRect.Top);
                }
                var visible = _uiAutomation.GetVisibleWindowBounds(pointerOriginHwnd, windowRect);
                return (visible.Left - initialWindowOrigin.X, visible.Top - initialWindowOrigin.Y);
            }

            // The part of the padded video that ever showed the window or a popup, in video pixels.
            PointerRect? usedArea = null;
            var paddedEncoderFailed = false;
            void TrackUsedArea(int sourceWidth, int sourceHeight)
            {
                if (!autoPadding || paddedEncoderFailed)
                {
                    return;
                }
                var content = grabber!.ContentBounds ?? new PointerRect(0, 0, sourceWidth, sourceHeight);
                var inVideo = MapToVideo(content, sourceWidth, sourceHeight, encoderW, encoderH, displayW, displayH);
                usedArea = usedArea is { } soFar ? Union(soFar, inVideo) : inVideo;

                // Record the padded frames too once a popup reaches past the window, or once the window is
                // resized: either way the window-only crop no longer shows what the window shows.
                if (paddedEncoder is null && grabber.WindowBounds is { } window &&
                    (!Contains(window, content) || sourceWidth != cropW || sourceHeight != cropH))
                {
                    try
                    {
                        paddedEncoder = Mp4SinkWriterEncoder.s_createNoClobber(
                            paddedPath!, encoderW, encoderH, options.Fps, IntermediateBitrate(encoderW, encoderH, options.Fps));
                        _logger.LogDebug("The window's content outgrew it at frame {Frame}; recording the padded frames too", frameIndex);
                    }
                    catch (Exception ex) when (IsRecoverableVideoOutputFailure(ex))
                    {
                        _logger.LogDebug(ex, "Could not start recording the padded frames");
                        paddedEncoderFailed = true;
                    }
                }
            }

            // The capture clock starts here, after frame artifact setup has created its staging
            // directory and opened the manifest and index writers. Starting it before that setup
            // charged the filesystem work to --duration, so on a loaded machine a short recording
            // could spend its whole budget before capturing anything. startedUtc marks the same
            // instant, so a frame's elapsedMs is an offset from the manifest's startedUtc.
            var stopwatch = Stopwatch.StartNew();
            var startedUtc = DateTimeOffset.UtcNow;
            cursorOverlay?.Start(Stopwatch.GetTimestamp());
            audioTrack?.Start(AudioTimeline.TimestampToHns(Stopwatch.GetTimestamp(), Stopwatch.Frequency));

            // sharesSourceBuffer: the frame is the capture source's own buffer, which must not be drawn on.
            async ValueTask CommitFrameAsync(byte[] processedFrame, (int X, int Y, int Width, int Height) contentCrop, bool sharesSourceBuffer = false)
            {
                var sampleIndex = frameIndex;
                var elapsedMs = Math.Max(0, (long)Math.Round(stopwatch.Elapsed.TotalMilliseconds));
                var slot = audioTrack is null
                    ? sampleIndex
                    : AudioTimeline.NextVideoSlot(lastSlot, stopwatch.Elapsed.TotalMilliseconds, options.Fps);

                // A frame that arrives after the deadline still lands within the requested length,
                // so neither the video nor its sound runs past --duration-sec.
                if (totalFrames is { } lastSlotAllowed)
                {
                    slot = Math.Min(slot, lastSlotAllowed - 1);
                }

                RecordFrameCursor? cursor = null;
                RecordFrameClick[]? clicks = null;
                byte[]? windowFrame = null;
                if (cursorOverlay is not null)
                {
                    if (sharesSourceBuffer)
                    {
                        processedFrame = (byte[])processedFrame.Clone();
                    }
                    var (originLeft, originTop) = CurrentCaptureOrigin();
                    var mapping = CursorFrameMapping.Create(
                        originLeft + contentCrop.X, originTop + contentCrop.Y, contentCrop.Width, contentCrop.Height,
                        encoderW, encoderH, displayW, displayH);
                    (cursor, clicks) = cursorOverlay.Apply(
                        processedFrame, encoderW, encoderH, mapping, Stopwatch.GetTimestamp());
                }

                if (frameOutput is not null)
                {
                    // Until a popup reaches past the window, save just the window, like the video; otherwise every
                    // image would be padded and need cutting down after the recording stops.
                    windowFrame = windowCrop is not null && paddedEncoder is null ? windowCrop.Apply(processedFrame) : null;
                    await frameOutput.WriteAsync(windowFrame ?? processedFrame, new RecordFrameSample
                    {
                        SampleIndex = sampleIndex,
                        ElapsedMs = elapsedMs,
                        MediaTimeMs = slot * 1000.0 / options.Fps,
                        Cursor = cursor,
                        Clicks = clicks,
                        WindowOnly = windowFrame is not null,
                    }).ConfigureAwait(false);
                }

                if (windowCrop is not null)
                {
                    encoder.WriteFrame(windowFrame ?? windowCrop.Apply(processedFrame), slot * frameDurationHns, frameDurationHns);
                    if (paddedEncoder is not null)
                    {
                        // A recording repeats a frame through any slot it skips, so its frames are numbered by slot.
                        paddedStartFrame ??= (int)slot;
                        try
                        {
                            paddedEncoder.WriteFrame(processedFrame, slot * frameDurationHns, frameDurationHns);
                        }
                        catch (Exception ex) when (IsRecoverableVideoOutputFailure(ex))
                        {
                            // Keep the window recording; the padded one is only needed to add the popups.
                            _logger.LogDebug(ex, "Recording the padded frames failed");
                            paddedEncoder.Dispose();
                            paddedEncoder = null;
                            paddedEncoderFailed = true;
                        }
                    }
                }
                else
                {
                    encoder.WriteFrame(
                        processedFrame,
                        slot * frameDurationHns,
                        frameDurationHns);
                }
                lastSlot = slot;
                audioTrack?.CommitVideo((slot + 1) * frameDurationHns);
                frameIndex++;
                if (!startedSignaled)
                {
                    startedSignaled = true;
                    onRecordingStarted?.Invoke(frameOutput?.IsActive == true);
                }

            }

            Exception? mp4Failure = null;
            long captureElapsedMs;
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    if (totalFrames.HasValue && TimelineFrames() >= totalFrames.Value)
                    {
                        break;
                    }

                    // Allow slow startup to produce its first frame.
                    if (totalFrames.HasValue && frameIndex > 0 &&
                        stopwatch.Elapsed.TotalSeconds >= options.DurationSec)
                    {
                        break;
                    }

                    if (useWgc && grabber!.IsClosed)
                    {
                        var closedLatest = grabber.TryGetLatest();
                        if (closedLatest is not null)
                        {
                            var (closedSrc, closedSw, closedSh, closedVersion) = closedLatest.Value;

                            if (ShouldEncodeClosedDrainFrame(closedVersion, lastEncodedVersion))
                            {
                                var closedCropW = isWholeWindowWgc ? closedSw : cropW;
                                var closedCropH = isWholeWindowWgc ? closedSh : cropH;
                                TrackUsedArea(closedSw, closedSh);
                                var closedFrame = ProcessFrame(
                                    closedSrc, closedSw, closedSh,
                                    cropX, cropY, closedCropW, closedCropH,
                                    encoderW, encoderH, displayW, displayH, background);
                                await CommitFrameAsync(
                                    closedFrame,
                                    ClampCropRect(cropX, cropY, closedCropW, closedCropH, closedSw, closedSh),
                                    sharesSourceBuffer: ReferenceEquals(closedFrame, closedSrc)).ConfigureAwait(false);
                            }
                        }
                        targetClosed = true;
                        _logger.LogDebug(
                            "WGC capture item closed mid-recording; finalizing {Frames} frames captured so far",
                            frameIndex);
                        break;
                    }

                    byte[] frame;
                    long sourceVersion = -1;
                    var frameCrop = (X: cropX, Y: cropY, Width: cropW, Height: cropH);
                    var sharesSourceBuffer = false;
                    if (useWgc)
                    {
                        var latest = grabber!.TryGetLatest();
                        if (latest is null)
                        {
                            await Task.Delay(5, ct).ConfigureAwait(false);
                            continue;
                        }
                        var (source, sw, sh, version) = latest.Value;

                        sourceVersion = version;
                        frameCrop = ClampCropRect(
                            cropX, cropY,
                            isWholeWindowWgc ? sw : cropW,
                            isWholeWindowWgc ? sh : cropH,
                            sw, sh);
                        frame = ProcessFrame(
                            source, sw, sh, frameCrop.X, frameCrop.Y,
                            frameCrop.Width,
                            frameCrop.Height,
                            encoderW, encoderH, displayW, displayH, background);
                        sharesSourceBuffer = ReferenceEquals(frame, source);
                        TrackUsedArea(sw, sh);
                    }
                    else if (initialDesktopFrame is { } initialFrame)
                    {
                        frame = initialFrame;
                        initialDesktopFrame = null;
                    }
                    else if (useScreen)
                    {
                        if (desktopBounds is { } expectedBounds)
                        {
                            try
                            {
                                if (_windowCapture.GetDesktopBounds() != expectedBounds)
                                {
                                    displayChanged = true;
                                    break;
                                }
                            }
                            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
                            {
                                _logger.LogWarning(ex, "The desktop is no longer available for capture.");
                                captureUnavailable = true;
                                break;
                            }
                        }
                        try
                        {
                            frame = _windowCapture.CaptureScreenPixels(
                                captureOriginLeft + cropX,
                                captureOriginTop + cropY,
                                cropW,
                                cropH,
                                encoderW,
                                encoderH,
                                displayW,
                                displayH);
                            if (desktopBounds.HasValue && frame.Length != checked(encoderW * encoderH * 4))
                            {
                                throw new InvalidOperationException("Desktop capture returned an incomplete pixel buffer.");
                            }
                            if (desktopBounds is { } capturedBounds && _windowCapture.GetDesktopBounds() != capturedBounds)
                            {
                                displayChanged = true;
                                break;
                            }
                        }
                        catch (Exception ex) when (desktopBounds.HasValue &&
                            ex is InvalidOperationException or System.ComponentModel.Win32Exception)
                        {
                            _logger.LogWarning(ex, "Desktop frame capture failed.");
                            captureUnavailable = true;
                            break;
                        }
                    }
                    else
                    {
                        var source = _windowCapture.CaptureWindowPixels((nint)hwnd, srcWidth, srcHeight);
                        frameCrop = ClampCropRect(cropX, cropY, cropW, cropH, srcWidth, srcHeight);
                        frame = ProcessFrame(
                            source, srcWidth, srcHeight,
                            frameCrop.X, frameCrop.Y, frameCrop.Width, frameCrop.Height,
                            encoderW, encoderH, displayW, displayH);
                        sharesSourceBuffer = ReferenceEquals(frame, source);
                    }

                    await CommitFrameAsync(frame, frameCrop, sharesSourceBuffer).ConfigureAwait(false);
                    if (useWgc)
                    {
                        lastEncodedVersion = sourceVersion;
                    }

                    var targetMs = TimelineFrames() * 1000.0 / options.Fps;
                    var delayMs = targetMs - stopwatch.Elapsed.TotalMilliseconds;
                    if (delayMs > 1)
                    {
                        try
                        {
                            await Task.Delay((int)delayMs, ct).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException)
                        {
                            break;
                        }
                    }
                }

                captureElapsedMs = Math.Max(1, (long)Math.Round(stopwatch.Elapsed.TotalMilliseconds));
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                captureElapsedMs = Math.Max(1, (long)Math.Round(stopwatch.Elapsed.TotalMilliseconds));
            }
            catch (Exception ex)
            {
                captureElapsedMs = Math.Max(1, (long)Math.Round(stopwatch.Elapsed.TotalMilliseconds));
                mp4Failure = ex;
            }

            if (frameIndex == 0 && ct.IsCancellationRequested)
            {
                if (frameOutput is not null)
                {
                    await frameOutput.AbortAsync().ConfigureAwait(false);
                }
                ct.ThrowIfCancellationRequested();
            }

            if (frameIndex == 0 && (captureUnavailable || displayChanged))
            {
                // Do not publish an empty recording when the desktop became unavailable.
                if (frameOutput is not null)
                {
                    await frameOutput.AbortAsync().ConfigureAwait(false);
                }

                throw new InvalidOperationException(
                    "The input desktop became unavailable or changed geometry before a frame could be captured.");
            }

            RecordAudioResult? audioResult = null;
            if (mp4Failure is null)
            {
                try
                {
                    if (audioTrack is not null)
                    {
                        // The track ends where the last frame's slot ends, so both streams have one length.
                        audioTrack.Finish(TimelineFrames() * frameDurationHns);
                        audioResult = DescribeAudio(options.Audio, audioTrack);
                    }
                    encoder.Complete();
                }
                catch (Exception ex) when (IsRecoverableVideoOutputFailure(ex))
                {
                    mp4Failure = ex;
                }
            }

            // Join the window recording and the padded frames recorded after a popup reached past the window,
            // then cut the result once to the window plus those popups. Without such a popup the window
            // recording is already the final video and nothing is re-encoded.
            RecordTrimPlan? trim = null;
            string? trimWarning = null;
            if (paddedEncoder is not null && mp4Failure is null)
            {
                try
                {
                    paddedEncoder.Complete();
                    trim = PlanTrim(usedArea!.Value, encoderW, encoderH, options.MaxEdge);
                    // The finished files stay open until their writers are released.
                    encoder.Dispose();
                    paddedEncoder.Dispose();
                    var trimClock = Stopwatch.StartNew();
                    TrimRecording(options.OutputPath, trim!, options.Fps, new RecordTrimSources(
                        paddedPath!, paddedStartFrame ?? (int)TimelineFrames(), windowCrop!, background ?? 0)
                    {
                        Audio = audioTrack is null ? null : LoopbackAudioCapture.AudioFormat,
                    });
                    _logger.LogDebug("Trimmed {Frames} frames to {Width}x{Height} in {Ms} ms",
                        frameIndex, trim!.OutputWidth, trim.OutputHeight, trimClock.ElapsedMilliseconds);
                }
                catch (Exception ex) when (ex is not OperationCanceledException && IsRecoverableVideoOutputFailure(ex))
                {
                    _logger.LogDebug(ex, "Could not add the menus that reached past the window");
                    trimWarning = "A menu or other popup reached past the window, or the window was resized, but the " +
                        $"recording could not be widened to show it, so only the window's first area is shown: {ex.Message}";
                    trim = null;
                }
            }
            if (paddedEncoderFailed && trim is null)
            {
                trimWarning ??= "A menu or other popup reached past the window, or the window was resized, but the " +
                    "recording could not be widened to show it, so only the window's first area is shown.";
            }
            if (options.Padding > 0 && !useWgc && !useScreen && string.IsNullOrEmpty(elementId))
            {
                trimWarning = "--padding needs Windows Graphics Capture, which isn't available here, so only the window was recorded.";
            }
            // Frame images are padded frames; cut them to whatever the final video shows.
            var frameTrim = trim ?? windowCrop;
            var videoWidth = trim?.OutputWidth ?? windowCrop?.OutputWidth ?? encoderW;
            var videoHeight = trim?.OutputHeight ?? windowCrop?.OutputHeight ?? encoderH;

            var elapsedMs = captureElapsedMs;
            var achievedFps = frameIndex * 1000.0 / elapsedMs;
            var cadenceRatio = achievedFps / options.Fps;
            var frameSamplesAccepted = frameOutput?.SamplesAccepted ?? 0;
            var frameAchievedFps = frameSamplesAccepted * 1000.0 / elapsedMs;
            var frameCadenceRatio = frameAchievedFps / options.Fps;
            var stopReason = mp4Failure is not null
                ? "mp4_failed"
                : displayChanged
                    ? "display_changed"
                : targetClosed
                    ? "target_closed"
                    : captureUnavailable
                        ? "capture_unavailable"
                        : ct.IsCancellationRequested ? "cancelled" : "duration_elapsed";

            if (mp4Failure is not null)
            {
                if (frameOutput is not null)
                {
                    frameArtifacts = await frameOutput.CompleteAfterVideoFailureAsync(
                        new RecordFrameCompletion
                        {
                            Status = "partial",
                            StopReason = stopReason,
                            StartedUtc = startedUtc,
                            ElapsedMs = elapsedMs,
                            AchievedFps = frameAchievedFps,
                            CadenceRatio = frameCadenceRatio,
                            VideoStatus = "failed",
                            VideoFrameCount = frameIndex,
                            // Reserve canonical .frames for successful MP4 pairs.
                            PublicationDirectory = $"{options.FramesDirectory}.partial-{Guid.NewGuid():N}",
                            Trim = frameTrim,
                        }).ConfigureAwait(false);
                }

                if (frameArtifacts is not null)
                {
                    throw new RecordPartialOutputException(
                        "MP4 recording failed, but partial frame artifacts were preserved.",
                        videoPath: null,
                        framesDirectory: frameArtifacts.Directory,
                        "Inspect the partial frame bundle, then retry the recording to produce the MP4.",
                        mp4Failure);
                }

                if (frameOutput?.Failure is not null)
                {
                    throw new RecordFrameOutputException(
                        "Frame artifact output failed and no recording artifact could be preserved.",
                        GetFrameOutputRecoveryHint(videoPreserved: false),
                        frameOutput.Failure);
                }

                ExceptionDispatchInfo.Capture(mp4Failure).Throw();
            }

            var fileSize = new FileInfo(options.OutputPath).Length;
            if (frameOutput is not null)
            {
                frameArtifacts = await frameOutput.CompleteAfterVideoSuccessAsync(
                    new RecordFrameCompletion
                    {
                        Status = desktopBounds.HasValue && (displayChanged || captureUnavailable) ? "partial" : "complete",
                        StopReason = stopReason,
                        StartedUtc = startedUtc,
                        ElapsedMs = elapsedMs,
                        AchievedFps = achievedFps,
                        CadenceRatio = cadenceRatio,
                        VideoStatus = "complete",
                        VideoFrameCount = frameIndex,
                        VideoFileSize = fileSize,
                        Trim = frameTrim,
                    }).ConfigureAwait(false);
            }

            if (frameOutput?.Failure is not null)
            {
                throw new RecordPartialOutputException(
                    "The MP4 was recorded successfully, but frame artifact output failed.",
                    options.OutputPath,
                    framesDirectory: null,
                    GetFrameOutputRecoveryHint(videoPreserved: true),
                    frameOutput.Failure);
            }

            List<string>? warnings = null;
            if (cadenceRatio < 0.90)
            {
                warnings = [$"Capture cadence was {cadenceRatio:P0} of the requested {options.Fps} fps."];
            }
            if (desktopBounds.HasValue && (displayChanged || captureUnavailable))
            {
                warnings ??= [];
                warnings.Add(displayChanged
                    ? "The desktop display bounds changed. Recording stopped before capturing pixels with a different coordinate mapping."
                    : "The input desktop became unavailable. Only frames captured before it was lost were retained.");
            }
            if (frameArtifacts?.Truncated == true)
            {
                warnings ??= [];
                warnings.Add(
                    $"Frame artifacts reached the {frameArtifacts.ByteLimit / 1024 / 1024} MiB bundle limit; " +
                    "the MP4 is complete, but only the indexed frame prefix was retained. " +
                    "Retry with a shorter duration, lower fps, or lower max-edge for complete frame evidence.");
            }
            if (cursorOverlay?.ClickTrackingUnavailable == true)
            {
                warnings ??= [];
                warnings.Add(
                    "Mouse clicks could not be tracked, so the recording shows the pointer without click rings " +
                    "and the frame index has no click events.");
            }
            if (grabber?.Warnings is { Count: > 0 } captureWarnings)
            {
                warnings ??= [];
                warnings.AddRange(captureWarnings);
            }
            if (trimWarning is not null)
            {
                warnings ??= [];
                warnings.Add(trimWarning);
            }
            if (audioTrack is not null)
            {
                if (audioTrack.Failure is { } audioFailure)
                {
                    warnings ??= [];
                    warnings.Add(
                        $"Audio capture stopped early ({audioFailure.Message}); the rest of the audio track is silent.");
                }
                else if (audioResult is { PeakLevel: 0 })
                {
                    warnings ??= [];
                    warnings.Add(options.Audio == RecordAudioMode.App
                        ? "The app played no sound while recording, so the audio track is silent. Use --audio system to include sound from other processes, such as Narrator."
                        : "Nothing played any sound while recording, so the audio track is silent.");
                }
            }
            return new RecordCaptureResult
            {
                Frames = frameIndex,
                Width = videoWidth,
                Height = videoHeight,
                FileSize = fileSize,
                Mode = mode,
                ElapsedMs = elapsedMs,
                AchievedFps = achievedFps,
                CadenceRatio = cadenceRatio,
                StopReason = stopReason,
                FrameArtifacts = frameArtifacts,
                Audio = audioResult,
                Coordinates = coordinates,
                Warnings = warnings?.ToArray(),
            };
        }
        finally
        {
            if (frameOutput is not null)
            {
                try
                {
                    await frameOutput.DisposeAsync().ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is ObjectDisposedException
                    or InvalidOperationException
                    or IOException
                    or UnauthorizedAccessException
                    or COMException)
                {
                    _logger.LogDebug(ex, "Could not clean up unpublished frame artifacts");
                }
            }
            grabber?.Dispose();
            cursorOverlay?.Dispose();
            paddedEncoder?.Dispose();
            if (paddedPath is not null && File.Exists(paddedPath))
            {
                File.Delete(paddedPath);
            }
        }
    }

    private static bool IsRecoverableVideoOutputFailure(Exception exception)
        => exception is IOException
            or UnauthorizedAccessException
            or InvalidOperationException
            or ExternalException;

    /// <summary>Opens the loopback stream for a recording; a seam so tests need no audio device.</summary>
    internal static Func<RecordAudioMode, int, ILoopbackAudioSource> s_openAudioSource =
        static (mode, processId) => LoopbackAudioCapture.Open(mode, processId);


    /// <returns>The opened stream, or null when the recording has no audio.</returns>
    private static ILoopbackAudioSource? OpenAudioSource(RecordOptions options, UiTarget? uiTarget, nint rootHwnd)
    {
        if (options.Audio == RecordAudioMode.None)
        {
            return null;
        }
        if (options.Audio == RecordAudioMode.System)
        {
            return s_openAudioSource(RecordAudioMode.System, 0);
        }
        if (uiTarget is null)
        {
            throw new ArgumentException(
                "App audio needs an app to record; use RecordAudioMode.System for a desktop recording.",
                nameof(options));
        }
        return s_openAudioSource(
            RecordAudioMode.App, AudioProcessId(uiTarget.ProcessId, LoopbackAudioCapture.FindFrameContentProcess(rootHwnd)));
    }

    /// <summary>The process whose sound <c>--audio app</c> records.</summary>
    /// <param name="windowProcessId">The process that owns the recorded window.</param>
    /// <param name="frameContentProcessId">See <see cref="LoopbackAudioCapture.FindFrameContentProcess"/>.</param>
    /// <remarks>
    /// Packaged apps such as Calculator draw inside a frame owned by ApplicationFrameHost, which
    /// plays no sound itself, so the app's own process is recorded instead.
    /// </remarks>
    /// <exception cref="RecordAudioUnavailableException">The window is a frame whose app can't be found.</exception>
    internal static int AudioProcessId(int windowProcessId, int? frameContentProcessId) => frameContentProcessId switch
    {
        null => windowProcessId,
        > 0 => frameContentProcessId.Value,
        _ => throw new RecordAudioUnavailableException(
            "Can't record only the app's audio: its window is hosted by ApplicationFrameHost and the app inside it couldn't be found.",
            "Restore the app's window and retry, or use --audio system to record everything the machine plays."),
    };

    private static RecordAudioResult DescribeAudio(RecordAudioMode mode, AudioTrackRecorder track)
    {
        var format = LoopbackAudioCapture.AudioFormat;
        return new RecordAudioResult
        {
            Mode = mode == RecordAudioMode.App ? "app" : "system",
            SampleRate = format.SampleRate,
            Channels = format.Channels,
            Bitrate = Mp4SinkWriterEncoder.AacBytesPerSecond * 8,
            DurationMs = AudioTimeline.FramesToHns(track.WrittenFrames, format.SampleRate) / 10_000,
            PeakLevel = Math.Round(track.PeakLevel, 3),
        };
    }

    private static string GetFrameOutputRecoveryHint(bool videoPreserved)
        => videoPreserved
            ? "Use the preserved MP4. Check available disk space and permissions, then retry with --frames and a new --output path."
            : "Check available disk space and permissions, then retry with --frames and a new --output path.";

    /// <summary>
    /// Called when Windows Graphics Capture fails to initialize. If the user did NOT explicitly
    /// pass <c>--capture-screen</c>, this throws an <see cref="InvalidOperationException"/> with a
    /// clear, actionable message — screen-DC capture is NOT a silent privacy-safe fallback.
    /// If <paramref name="captureScreenRequested"/> is <see langword="true"/>, a warning is emitted
    /// and the caller proceeds with the screen-DC path that the user consented to.
    /// </summary>
    /// <param name="inner">The original WGC init exception (used as inner exception).</param>
    /// <param name="captureScreenRequested">Whether the user passed <c>--capture-screen</c>.</param>
    /// <param name="logger">Logger for the consent-granted warning.</param>
    internal static void EnsureWgcFallbackConsented(Exception inner, bool captureScreenRequested, ILogger logger)
    {
        if (!captureScreenRequested)
        {
            throw new InvalidOperationException(
                "Windows Graphics Capture is unavailable on this system/session. " +
                "Re-run with --capture-screen to record via screen capture " +
                "(note: this may include other windows overlapping the target).", inner);
        }
        logger.LogWarning(
            "WGC init failed; falling back to screen-DC capture as requested by --capture-screen. " +
            "Overlapping windows may be captured.");
    }

    internal static bool ShouldEncodeClosedDrainFrame(long cachedVersion, long lastEncodedVersion) => cachedVersion != lastEncodedVersion;

}
