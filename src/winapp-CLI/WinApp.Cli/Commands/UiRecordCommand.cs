// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.CommandLine;
using System.CommandLine.Invocation;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Spectre.Console;
using WinApp.Cli.ExecutionTargets.Abstractions;
using WinApp.Cli.Helpers;
using WinApp.Cli.Services;

namespace WinApp.Cli.Commands;

internal class UiRecordCommand : Command, IShortDescription, IHelpExamples
{
    internal static readonly Option<bool> FramesOption = new("--frames")
    {
        Description = "Write timestamped JPEGs, frames.ndjson, and manifest.json to <output-name>.frames. Supports 1-30 fps and max-edge 64-4096 (default 1280), with a 1 GiB frame-data cap.",
    };

    internal static readonly Option<bool> OverwriteOption = new("--overwrite")
    {
        Description = "Replace an existing recording only after the new take finishes. Previous frame bundles are retained under a .previous-<id> directory.",
    };

    internal static readonly Option<bool> CursorOption = new("--cursor")
    {
        Description = "Draw the mouse pointer into the video, with a short ring where each click happens. With --frames, frames.ndjson also records the pointer position and clicks.",
    };

    internal static readonly Option<bool> NoClickHighlightOption = new("--no-click-highlight")
    {
        Description = "With --cursor, draw the pointer but no click rings.",
    };

    internal const string AudioApp = "app";
    internal const string AudioSystem = "system";

    internal static readonly Option<RecordAudioSource?> AudioOption = EnumOption.Configure(
        new Option<RecordAudioSource?>("--audio")
        {
            Description = "Also record sound into the MP4 as an AAC track. 'app' records only the target app and its child processes; " +
                "it is the default when recording an app on this machine. 'system' records everything the machine plays, " +
                "including Narrator, notifications, and other apps; it is the default for a whole desktop and with --on sandbox, " +
                "where it records only the Sandbox's sound. Fails instead of recording a silent video when the sound can't be captured.",
            Arity = ArgumentArity.ZeroOrOne,
        },
        hint: (result, value) => result.Parent?.Parent is System.CommandLine.Parsing.CommandResult { Command: UiRecordCommand }
            ? $"To record an element, put it before the options: winapp ui record {UiCommandAdvice.QuoteSelector(value)} -a <app> --audio"
            : null);

    internal static readonly Option<string> PaddingOption = new("--padding")
    {
        Description = "Empty space around the window, for menus and flyouts that reach past its edge. " +
            "'auto' (default) trims the video to the window plus any popup that appeared; a number keeps that many " +
            "pixels on every side, cutting off popups beyond it; 0 records only the window. Whole-window recordings only.",
        HelpName = "px",
    };

    internal static readonly Option<string> BackgroundOption = new("--background")
    {
        Description = "Color of the empty space around the window: #RRGGBB, or black (default), white, green, blue, magenta. " +
            "Use a key color such as #00FF00 to remove it in a video editor; video compression softens the key edge slightly.",
        HelpName = "color",
    };

    public string ShortDescription => "Record a window or element region to MP4";

    /// <summary>How the "others can use the desktop" notice starts, so routed output can stream it.</summary>
    internal const string DesktopNoticePrefix = "Other commands can use the desktop while this records";

    public IReadOnlyList<string> Examples { get; } =
    [
        "winapp ui record <selector> -w <hwnd> --duration-sec 5",
        "winapp ui record -a <app> --cursor --audio --duration-sec 10 -o demo.mp4",
        "winapp ui record -w <hwnd> --padding 40 --background \"#00FF00\" -o green-screen.mp4",
    ];

    public string? Usage => "winapp ui record [<selector>] (-a <app> | -w <hwnd>) [options]";

    public UiRecordCommand()
        : base("record", "Record the target window (or an element's region) to an H.264 MP4 video. " +
               "By default records until Ctrl+C or redirected-stdin newline/EOF. " +
               "Use --duration-sec for a timed run, --frames for timestamped JPEG evidence, " +
               "and --capture-screen for overlays from other processes. The app's own menus and flyouts are " +
               "recorded without it. " +
               "Other winapp ui commands can drive the app while it records, so starting a recording and " +
               "then running 'winapp ui invoke' from another shell captures that action. Their activity may " +
               "appear in the video. To keep other workflows off the desktop until it ends, set the same " +
               "WINAPP_UI_WORKFLOW_ID on this recording and on the commands it should capture.")
    {
        Arguments.Add(SharedUiOptions.SelectorArgument);
        Options.Add(SharedUiOptions.AppOption);
        Options.Add(SharedUiOptions.WindowOption);
        Options.Add(SharedUiOptions.DurationSecOption);
        Options.Add(SharedUiOptions.FpsOption);
        Options.Add(SharedUiOptions.MaxEdgeOption);
        Options.Add(SharedUiOptions.CaptureScreenOption);
        Options.Add(SharedUiOptions.OutputOption);
        Options.Add(FramesOption);
        Options.Add(OverwriteOption);
        Options.Add(CursorOption);
        Options.Add(NoClickHighlightOption);
        Options.Add(AudioOption);
        Options.Add(PaddingOption);
        Options.Add(BackgroundOption);
        Options.Add(WinAppRootCommand.JsonOption);
        UiQueryOptions.AddTo(this);
    }

    public class Handler(
        IUiTargetResolver targetResolver,
        IUiAutomation uiAutomation,
        IUiSelectorParser selectorParser,
        IUiRecordingService recordingService,
        IWindowCapture windowCapture,
        ISystemUiQuery systemQuery,
        IAnsiConsole ansiConsole,
        IInteractiveDesktopLock desktopLock,
        ILogger<UiRecordCommand> logger) : UiCoordinatedAction(desktopLock, logger)
    {
        // Test seams: override Console.IsInputRedirected and Console.In without process-level side effects.
        internal static Func<bool>? s_isInputRedirectedOverride;
        internal static TextReader? s_stdinOverride;

        // Prevents the stdin monitor from racing disposal of its cancellation source.
        private volatile bool _stdinMonitorStopped;
        private UiRecordResolvedOptions? _resolvedOptions;
        private int? _padding;
        private int _background;

        protected override string Operation => "ui record";

        /// <summary>
        /// Recording shares the turn: it pins its owner for the whole capture, but same-workflow input
        /// may interleave so a workflow can record itself driving the app.
        /// </summary>
        /// <remarks>
        /// With no <c>WINAPP_UI_WORKFLOW_ID</c> the recording is a one-command owner that nothing else
        /// can join. It hands that turn off once its first frame lands, so other commands can drive the
        /// app while it records, and says so. The PrintWindow fallback is the exception: it may
        /// foreground the window at any frame, so it keeps the desktop for its whole length.
        /// </remarks>
        protected override UiTurnMode ResolveMode(ParseResult parseResult) => UiTurnMode.TurnShared;

        /// <summary>The console this verb reports through, shared with any derived verb.</summary>
        protected IAnsiConsole Output => ansiConsole;

        /// <summary>
        /// What is being recorded, resolved from this verb's own command line.
        /// </summary>
        /// <remarks>
        /// The one thing that differs between recording an app on this desktop and recording an
        /// execution target's whole desktop. Everything after it — option validation, output paths,
        /// cadence, frame artifacts, partial-output handling, and the JSON contract — is identical,
        /// and is shared rather than reimplemented so the two can never drift apart.
        /// </remarks>
        protected virtual Task<UiTarget> ResolveSubjectAsync(
            ParseResult parseResult,
            CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(parseResult);

            return targetResolver.ResolveAsync(
                parseResult.GetValue(SharedUiOptions.AppOption),
                parseResult.GetValue(SharedUiOptions.WindowOption),
                cancellationToken);
        }

        /// <summary>Checks that the command line names something to record.</summary>
        /// <returns>False when it does not, after reporting why.</returns>
        protected virtual bool TrySelectSubject(ParseResult parseResult, bool json)
        {
            ArgumentNullException.ThrowIfNull(parseResult);

            if (!string.IsNullOrWhiteSpace(parseResult.GetValue(SharedUiOptions.AppOption)) ||
                parseResult.GetValue(SharedUiOptions.WindowOption) is not null)
            {
                return true;
            }

            UiErrors.MissingApp(logger, json);
            return false;
        }

        /// <summary>The element whose region to crop to, or null for the whole window.</summary>
        protected virtual string? ElementSelector(ParseResult parseResult)
        {
            ArgumentNullException.ThrowIfNull(parseResult);

            return parseResult.GetValue(SharedUiOptions.SelectorArgument);
        }

        /// <summary>Whether to capture the screen region rather than the window's own frames.</summary>
        protected virtual bool CaptureScreen(ParseResult parseResult)
        {
            ArgumentNullException.ThrowIfNull(parseResult);

            return parseResult.GetValue(SharedUiOptions.CaptureScreenOption);
        }

        /// <summary>Whether to draw the pointer, and whether to draw click rings with it.</summary>
        protected virtual (bool Cursor, bool ClickHighlight) PointerOverlay(ParseResult parseResult)
        {
            ArgumentNullException.ThrowIfNull(parseResult);

            return (parseResult.GetValue(CursorOption), !parseResult.GetValue(NoClickHighlightOption));
        }

        /// <summary>Raw <c>--padding</c> and <c>--background</c>, or nulls for verbs that don't offer them.</summary>
        protected virtual (string? Padding, string? Background) Framing(ParseResult parseResult)
        {
            ArgumentNullException.ThrowIfNull(parseResult);

            return (parseResult.GetValue(PaddingOption), parseResult.GetValue(BackgroundOption));
        }

        /// <summary>How the recording is described while it runs.</summary>
        protected virtual string DescribeSubject(UiTarget uiTarget)
        {
            ArgumentNullException.ThrowIfNull(uiTarget);

            return $"\"{uiTarget.WindowTitle ?? ""}\" (PID {uiTarget.ProcessId})";
        }

        /// <summary>Records the current desktop rather than resolving an application window.</summary>
        protected virtual bool IsDesktop => false;

        /// <summary>The execution target that produced the recording, or null for this machine.</summary>
        protected virtual ExecutionTargetScope? Scope => null;

        protected override int? Preflight(ParseResult parseResult)
        {
            var json = parseResult.GetValue(WinAppRootCommand.JsonOption);
            if (UiRecordOptionValidator.Validate(parseResult, out var validated, desktop: IsDesktop) is { } optionError)
            {
                return ReportOptionError(parseResult, optionError);
            }
            _resolvedOptions = validated;

            var (cursor, clickHighlight) = PointerOverlay(parseResult);
            if (!cursor && !clickHighlight)
            {
                return ReportOptionError(parseResult, new UiRecordOptionError(
                    UiJsonError.CodeInvalidArguments,
                    "--no-click-highlight only applies with --cursor.",
                    "Add --cursor to draw the pointer, or remove --no-click-highlight."));
            }

            if (!TrySelectSubject(parseResult, json))
            {
                return 1;
            }

            var (padding, background) = Framing(parseResult);
            var wholeWindow = !IsDesktop && !CaptureScreen(parseResult) && ElementSelector(parseResult) is null &&
                !UiQueryOptions.HasElementFilters(parseResult);
            if (UiRecordOptionValidator.ParseFraming(padding, background, wholeWindow, out _padding, out _background) is { } framingError)
            {
                return ReportOptionError(parseResult, framingError);
            }

            return ValidateElementFilters(parseResult, json);
        }

        /// <summary>Validates <c>--type</c>/<c>--root</c>/<c>--class-name</c> for verbs that accept them.</summary>
        protected virtual int? ValidateElementFilters(ParseResult parseResult, bool json)
            => UiQueryOptions.ValidateWithOptionalSelector(parseResult, ElementSelector(parseResult), logger, json);

        protected virtual int ReportOptionError(ParseResult parseResult, UiRecordOptionError error)
        {
            UiJsonError.Emit(
                parseResult.GetValue(WinAppRootCommand.JsonOption), error.Code, error.Message,
                errorOut: parseResult.InvocationConfiguration.Error, recoveryHint: error.RecoveryHint);
            logger.LogError("{Symbol} {Message}", UiSymbols.Error, error.Message);
            return 1;
        }

        protected override async Task<int> ExecuteAsync(ParseResult parseResult, IUiTurn turn, CancellationToken cancellationToken)
        {
            var json = parseResult.GetValue(WinAppRootCommand.JsonOption);
            var quiet = parseResult.GetValue(WinAppRootCommand.QuietOption);
            var selector = ElementSelector(parseResult);
            var captureScreen = CaptureScreen(parseResult);
            var (filePath, framesDirectory, maxEdge, durationSec, fps, audio) = _resolvedOptions ??
                throw new InvalidOperationException("Recording options are resolved during preflight.");
            var overwrite = parseResult.GetValue(OverwriteOption);

            // Set _stdinMonitorStopped before disposing this source.
            var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            _stdinMonitorStopped = false;
            UiTarget? uiTarget = null;
            try
            {
                RecordingArtifactPublisher.ValidateDestination(filePath, GetFramesDirectory(filePath), overwrite);
                Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);

                uiTarget = IsDesktop ? null : await ResolveSubjectAsync(parseResult, cancellationToken);
                if (uiTarget is not null && (selector is not null || UiQueryOptions.HasElementFilters(parseResult)))
                {
                    var exact = await UiQueryOptions.ResolveExactSelectorAsync(
                        parseResult, selectorParser, uiAutomation, uiTarget, selector, searchOtherWindows: true, cancellationToken);
                    if (exact is null)
                    {
                        UiErrors.ElementNotFound(logger, UiQueryOptions.Describe(parseResult, selector), json, target: uiTarget);
                        return 1;
                    }
                    selector = exact.Selector!;

                    // The recorder resolves this slug again, main window first. When the unique match is
                    // in another window (an owned dialog or popup), a same-named main-window element would
                    // fail that lookup as a changed slug, so record from the match's own window.
                    if (exact.WindowHandle is long matchHwnd && matchHwnd != 0 && matchHwnd != uiTarget.WindowHandle)
                    {
                        uiTarget = new UiTarget
                        {
                            ProcessId = uiTarget.ProcessId,
                            ProcessName = uiTarget.ProcessName,
                            WindowTitle = uiTarget.WindowTitle,
                            WindowHandle = matchHwnd,
                            IsExplicitWindow = true,
                        };
                    }
                }

                var isStdinRedirected = s_isInputRedirectedOverride?.Invoke() ?? Console.IsInputRedirected;

                if (!json && !quiet)
                {
                    var until = durationSec > 0
                        ? $"{durationSec}s"
                        : isStdinRedirected ? "Ctrl+C, newline/EOF on stdin" : "Ctrl+C";
                    var destinations = framesDirectory is null
                        ? filePath
                        : $"{filePath}; frame artifacts: {framesDirectory}";
                    var subject = uiTarget is null ? "the guest desktop" : DescribeSubject(uiTarget);
                    var targetSelector = Environment.GetEnvironmentVariable(UiCommandAdvice.TargetVariable);
                    var sound = audio switch
                    {
                        RecordAudioMode.App => ", with the app's sound",
                        RecordAudioMode.System when !string.IsNullOrEmpty(targetSelector) =>
                            $", with all sound the {targetSelector} plays",
                        RecordAudioMode.System when uiTarget is null => ", with all of its sound",
                        RecordAudioMode.System => ", with ALL sound this machine plays (every app, Narrator, notifications)",
                        _ => "",
                    };
                    ansiConsole.MarkupLine($"[grey]Recording {Markup.Escape(subject)} to {Markup.Escape(destinations)} — until {until}, {fps} fps{Markup.Escape(sound)}…[/]");
                }

                var desktopNotice = DesktopNotice(turn, captureScreen);

                // Stops received before the first frame wait for encoder readiness.
                var readyTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

                // Only unbounded recordings use redirected stdin as a stop signal.
                if (isStdinRedirected && durationSec == 0)
                {
                    var stdinReader = s_stdinOverride ?? Console.In;
                    StdinStopMonitor.Start(stdinReader, readyTcs.Task, () => CancelFromStdinMonitor(linkedCts));
                }

                void OnRecordingStarted(bool frameArtifactsActive)
                {
                    readyTcs.TrySetResult();

                    if (json)
                    {
                        var startedEvent = new UiRecordStartedEvent
                        {
                            Path = filePath,
                            Fps = fps,
                            DurationSec = durationSec,
                            FramesDirectory = frameArtifactsActive ? framesDirectory : null,
                            FramesManifest = frameArtifactsActive ? Path.Join(framesDirectory!, "manifest.json") : null,
                            FramesIndex = frameArtifactsActive ? Path.Join(framesDirectory!, "frames.ndjson") : null,
                            Audio = DescribeAudioMode(audio),
                            DesktopNotice = desktopNotice,
                        };
                        parseResult.InvocationConfiguration.Error.WriteLine(
                            JsonSerializer.Serialize(startedEvent, UiJsonLineContext.Default.UiRecordStartedEvent));
                    }
                }

                var (cursor, clickHighlight) = PointerOverlay(parseResult);
                var options = new RecordOptions
                {
                    OutputPath = filePath,
                    Overwrite = overwrite,
                    DurationSec = durationSec,
                    Fps = fps,
                    MaxEdge = maxEdge,
                    CaptureScreen = captureScreen,
                    FramesDirectory = framesDirectory,
                    Cursor = cursor,
                    ClickHighlight = clickHighlight,
                    Audio = audio,
                    Padding = _padding,
                    BackgroundColor = _background,
                };

                var (result, coordinationWarning, handedOff) = await RecordUnderTurnAsync(
                    turn, uiTarget, selector, options, captureScreen, json, quiet, desktopNotice,
                    OnRecordingStarted, parseResult.InvocationConfiguration.Error, linkedCts.Token).ConfigureAwait(false);

                if (result is null)
                {
                    // The target was refused from inside the section and the reason already reported.
                    return 1;
                }

                // Merged here rather than inside the helper because RecordCaptureResult is engine-owned
                // and immutable; the coordination note is a CLI concern layered on top of it.
                var allWarnings = coordinationWarning is null
                    ? result.Warnings
                    : [.. result.Warnings ?? [], coordinationWarning];

                if (json)
                {
                    var payload = new UiRecordResult
                    {
                        Path = filePath,
                        DurationSec = durationSec,
                        Fps = fps,
                        Frames = result.Frames,
                        Width = result.Width,
                        Height = result.Height,
                        FileSize = result.FileSize,
                        Codec = "h264",
                        Mode = result.Mode,
                        ElapsedMs = result.ElapsedMs,
                        AchievedFps = result.AchievedFps,
                        CadenceRatio = result.CadenceRatio,
                        StopReason = result.StopReason,
                        FrameArtifacts = result.FrameArtifacts,
                        Audio = result.Audio,
                        Warnings = allWarnings,
                        DesktopNotice = handedOff ? desktopNotice : null,
                        ExecutionTarget = Scope,
                        Coordinates = result.Coordinates,
                    };
                    ansiConsole.Profile.Out.Writer.WriteLine(
                        JsonSerializer.Serialize(payload, UiJsonContext.Default.UiRecordResult));
                    return 0;
                }
                logger.LogInformation(
                    "Recorded {Frames} frames ({Width}x{Height}, h264) to {Path} ({Size}KB)",
                    result.Frames, result.Width, result.Height, filePath, result.FileSize / 1024);
                if (result.Audio is { } audioTrack)
                {
                    logger.LogInformation(
                        "Audio: {Mode} sound, AAC {Rate} Hz {Channels}-channel, peak level {Peak:P0}",
                        audioTrack.Mode, audioTrack.SampleRate, audioTrack.Channels, audioTrack.PeakLevel);
                }
                foreach (var warning in allWarnings ?? [])
                {
                    logger.LogWarning("{Symbol} {Warning}", UiSymbols.Warning, warning);
                }
                return 0;
            }
            catch (RecordPartialOutputException partialEx)
            {
                UiJsonError.Emit(
                    json,
                    UiJsonError.CodePartialOutput,
                    partialEx.Message,
                    details: partialEx.InnerException?.GetType().Name,
                    errorOut: parseResult.InvocationConfiguration.Error,
                    recoveryHint: partialEx.RecoveryHint,
                    partialOutput: new UiPartialOutputInfo
                    {
                        VideoPath = partialEx.VideoPath,
                        FramesDirectory = partialEx.FramesDirectory,
                    });
                logger.LogError("{Symbol} {Message}", UiSymbols.Error, partialEx.Message);
                if (!json)
                {
                    if (partialEx.VideoPath is not null)
                    {
                        logger.LogError("{Symbol} Preserved MP4: {Path}", UiSymbols.Error, partialEx.VideoPath);
                    }
                    if (partialEx.FramesDirectory is not null)
                    {
                        logger.LogError(
                            "{Symbol} Preserved frame artifacts: {Path}",
                            UiSymbols.Error,
                            partialEx.FramesDirectory);
                    }
                    logger.LogError("{Symbol} Recovery: {RecoveryHint}", UiSymbols.Error, partialEx.RecoveryHint);
                }
                return 1;
            }
            catch (RecordFrameOutputException frameEx)
            {
                UiJsonError.Emit(
                    json,
                    UiJsonError.CodeFrameOutputFailed,
                    frameEx.Message,
                    details: frameEx.InnerException?.GetType().Name,
                    errorOut: parseResult.InvocationConfiguration.Error,
                    recoveryHint: frameEx.RecoveryHint);
                logger.LogError("{Symbol} {Message}", UiSymbols.Error, frameEx.Message);
                if (!json)
                {
                    logger.LogError("{Symbol} Recovery: {RecoveryHint}", UiSymbols.Error, frameEx.RecoveryHint);
                }
                return 1;
            }
            catch (RecordAudioUnavailableException audioEx)
            {
                // Audio was asked for and can't be had. No MP4 was written: a silent video would
                // look like a recording where nothing was said.
                UiJsonError.Emit(
                    json,
                    UiJsonError.CodeAudioUnavailable,
                    audioEx.Message,
                    details: audioEx.InnerException is { } inner ? $"0x{inner.HResult:X8}" : null,
                    errorOut: parseResult.InvocationConfiguration.Error,
                    recoveryHint: audioEx.RecoveryHint);
                logger.LogError("{Symbol} {Message}", UiSymbols.Error, audioEx.Message);
                if (!json)
                {
                    logger.LogError("{Symbol} Recovery: {RecoveryHint}", UiSymbols.Error, audioEx.RecoveryHint);
                }
                return 1;
            }
            catch (UiAmbiguousSelectorException ambiguousEx)
            {
                UiErrors.AmbiguousSelector(logger, ambiguousEx.Message, json);
                return 1;
            }
            catch (UiElementOffscreenException offscreenEx)
            {
                const string offscreenMsg = "Element is entirely offscreen / has no visible area to capture; nothing to record. Bring the window/element into view or pass a different selector.";
                logger.LogError("{Symbol} {Message}", UiSymbols.Error, offscreenMsg);
                UiJsonError.Emit(json, UiJsonError.CodeElementNotFound, offscreenMsg, offscreenEx.Selector);
                return 1;
            }
            catch (UiElementNotFoundException notFoundEx)
            {
                UiErrors.ElementNotFound(logger, notFoundEx.Selector, json, target: uiTarget);
                return 1;
            }
            catch (ForegroundLostException foregroundEx)
            {
                // The engine refused to record because the target never reached the foreground, so every
                // screen frame would have been of the wrong window. Same precise contract as the
                // pre-injection foreground guard, and no MP4 is produced.
                logger.LogError("{Symbol} {Message}", UiSymbols.Error, foregroundEx.Message);
                UiJsonError.Emit(json, UiJsonError.CodeForegroundNotTarget, foregroundEx.Message,
                    errorOut: parseResult.InvocationConfiguration.Error);
                return 1;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // Native Ctrl+C / coordinator cancellation before capture started. There is no finalized
                // MP4 to preserve, so this is NOT a completed command: swallowing it would make the
                // coordinator see a normal body return and renew the owner's idle grace for a command that
                // produced nothing. An ACTIVE recording that observes cancellation instead finalizes its
                // MP4 and RETURNS success, so it never reaches this catch and still renews.
                logger.LogDebug("Recording cancelled before capture started; propagating to coordination.");
                throw;
            }
            catch (OperationCanceledException) when (linkedCts.IsCancellationRequested)
            {
                // Defensive: the stdin stop-monitor only arms after encoder readiness, so this is the
                // narrow race where it fires between readiness and the first frame. The workflow asked its
                // own recording to stop rather than abandoning the command, so it keeps its turn.
                logger.LogDebug("Recording stopped via stdin before capture started.");
                return 1;
            }
            catch (System.Runtime.InteropServices.COMException comEx)
            {
                logger.LogDebug("COM error: {HResult} {StackTrace}", comEx.HResult, comEx.StackTrace);
                UiErrors.GenericError(logger, comEx, json);
                return 1;
            }
            catch (Exception ex) when (!UiCoordinatedAction.IsCoordinationFault(ex))
            {
                UiErrors.GenericError(logger, ex, json);
                return 1;
            }
            finally
            {
                _stdinMonitorStopped = true;
                linkedCts.Dispose();
            }
        }

        /// <summary>
        /// Runs the recording, holding <c>active.lock</c> only for as long as the capture mode actually
        /// needs the desktop to itself.
        /// </summary>
        /// <remarks>
        /// <para>
        /// WGC and screen-DC recording touch the desktop only while starting up — restoring a minimized
        /// window and taking the foreground — so the section is released as soon as the first frame is
        /// committed. That is what lets a workflow record itself typing: the recording keeps the turn
        /// (<see cref="UiTurnMode.TurnShared"/>) while same-workflow input takes the section between
        /// frames.
        /// </para>
        /// <para>
        /// PrintWindow is different. When the host has no frame-capture support, <em>any</em> frame can
        /// hit the engine's blank-frame retry, which foregrounds the window to recover — mid-recording,
        /// with no warning. Releasing the section there would let that retry fight another command for
        /// the foreground, so the section is held for the whole recording and the caller is told plainly
        /// that input cannot interleave on this host.
        /// </para>
        /// </remarks>
        private async Task<(RecordCaptureResult? Result, string? CoordinationWarning, bool HandedOff)> RecordUnderTurnAsync(
            IUiTurn turn,
            UiTarget? uiTarget,
            string? selector,
            RecordOptions options,
            bool captureScreen,
            bool json,
            bool quiet,
            string? desktopNotice,
            Action<bool> onRecordingStarted,
            TextWriter errorOut,
            CancellationToken ct)
        {
            // The target was resolved before this command queued for the desktop, so re-confirm it from
            // inside the section: the window could have closed while waiting and had its handle reused,
            // and a recording of the wrong application is indistinguishable from a correct one.
            bool TargetStillValid() => uiTarget is null || DesktopTargetValidation.TryConfirmTargetWindow(
                systemQuery, uiTarget.WindowHandle, uiTarget.ProcessId, logger, json, "record", errorOut);

            var predictedMode = PredictMode(captureScreen);
            var holdForWholeRecording = predictedMode == "printwindow";

            if (holdForWholeRecording)
            {
                const string warning =
                    "This host has no frame-capture support, so recording falls back to PrintWindow, whose " +
                    "blank-frame recovery can foreground the window at any point. The desktop is therefore " +
                    "held for the whole recording and other winapp ui commands — including ones sharing this " +
                    "workflow id — will wait until it finishes.";
                if (!json && !quiet)
                {
                    logger.LogWarning("{Symbol} {Message}", UiSymbols.Warning, warning);
                }

                RecordCaptureResult heldResult;
                await using (await turn.EnterAsync(ct).ConfigureAwait(false))
                {
                    if (!TargetStillValid())
                    {
                        return (null, null, false);
                    }

                    heldResult = await recordingService
                        .RecordAsync(uiTarget!, selector, options, ct, onRecordingStarted).ConfigureAwait(false);
                }

                AssertPredictedMode(predictedMode, heldResult);
                return (heldResult, warning, false);
            }

            // RunContinuationsAsynchronously is mandatory: without it, TrySetResult below would run this
            // method's continuation ON the engine's capture thread, inside its first-frame callback, and
            // the section disposal would happen there too.
            var startedTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            void OnStarted(bool frameArtifactsActive)
            {
                // Signal FIRST. The outer notification writes the "recording started" JSON, and a caller
                // reading stderr slowly can block that write for an unbounded time. Setting the result
                // first means the awaiting continuation (scheduled asynchronously, see above) can release
                // the desktop section even while this engine thread is still stuck in that write —
                // otherwise one slow reader would hold the desktop lock for every other command.
                // The callback never disposes the section itself: disposal is async and belongs to this
                // method, and doing it here would block the engine's capture loop on a file lock.
                startedTcs.TrySetResult();
                onRecordingStarted(frameArtifactsActive);
            }

            var section = await turn.EnterAsync(ct).ConfigureAwait(false);
            var released = false;

            async Task ReleaseOnceAsync()
            {
                // Exactly once, whichever of the two outcomes below happens first — and again from the
                // finally, in case neither did (a synchronous throw before any frame).
                if (released)
                {
                    return;
                }

                released = true;
                await section.DisposeAsync().ConfigureAwait(false);
            }

            try
            {
                if (!TargetStillValid())
                {
                    // The finally below releases the section.
                    return (null, null, false);
                }

                var recordTask = uiTarget is null
                    ? recordingService.RecordDesktopAsync(options, ct, OnStarted)
                    : recordingService.RecordAsync(uiTarget, selector, options, ct, OnStarted);

                // Race the two ways the desktop stops being needed: the first frame landed, or the
                // recording ended before producing one (fault, cancellation, or a zero-frame run). Waiting
                // only on the started signal would hang forever on the second case.
                await Task.WhenAny(startedTcs.Task, recordTask).ConfigureAwait(false);
                await ReleaseOnceAsync().ConfigureAwait(false);

                // With no workflow id nobody can join this recording's turn, so holding it would only
                // make every other command — including the input this recording exists to capture —
                // wait until it ends. Once the first frame has landed it no longer needs the desktop, so
                // it gives the turn back and tells the user that others may now appear in the video.
                // CancellationToken.None: a Ctrl+C here must still finalize the MP4, not abort the hand-off.
                var handedOff = false;
                if (startedTcs.Task.IsCompleted)
                {
                    handedOff = await turn.HandOffAnonymousTurnAsync(CancellationToken.None).ConfigureAwait(false);
                    logger.LogDebug("Recording started; UI turn handed off: {HandedOff}", handedOff);
                    if (handedOff && desktopNotice is not null && !json && !quiet)
                    {
                        errorOut.WriteLine(desktopNotice);
                    }
                }

                var result = await recordTask.ConfigureAwait(false);
                AssertPredictedMode(predictedMode, result);
                return (result, null, handedOff);
            }
            finally
            {
                await ReleaseOnceAsync().ConfigureAwait(false);
            }
        }

        /// <summary>
        /// The capture mode the engine will pick: screen DC when asked for, else WGC when the host supports
        /// frame capture, else PrintWindow.
        /// </summary>
        /// <remarks>
        /// Mirrors the engine's own selection in UiRecordingService, and is asserted against the result so
        /// this prediction cannot silently drift away from the engine.
        /// </remarks>
        private string PredictMode(bool captureScreen) => IsDesktop || captureScreen
            ? "screen"
            : windowCapture.IsFrameCaptureSupported ? "wgc" : "printwindow";

        /// <summary>
        /// What to tell the user when this recording lets other commands use the desktop while it runs:
        /// a recording with no workflow id, except the PrintWindow fallback, which keeps the desktop.
        /// </summary>
        private string? DesktopNotice(IUiTurn turn, bool captureScreen)
        {
            var mode = PredictMode(captureScreen);
            if (turn.HasWorkflowId || mode == "printwindow")
            {
                return null;
            }

            var appears = mode == "screen"
                ? "anything they bring on screen may appear in the video"
                : "their activity in this window may appear in the video";
            return $"{DesktopNoticePrefix}, and {appears}. " +
                $"Set {UiOwnerResolver.WorkflowIdVariable} on this and the commands you want to capture to keep the desktop to yourself.";
        }

        /// <summary>
        /// Fails loudly when the engine chose a different capture mode than this command predicted.
        /// </summary>
        /// <remarks>
        /// The section-holding decision above is derived from a prediction, so a future engine change that
        /// altered mode selection would silently release the desktop mid-PrintWindow recording. Comparing
        /// against the reported mode turns that into a visible failure instead.
        /// </remarks>
        private void AssertPredictedMode(string predictedMode, RecordCaptureResult result)
        {
            if (result.Mode is { } actual && !string.Equals(actual, predictedMode, StringComparison.Ordinal))
            {
                logger.LogWarning(
                    "{Symbol} Recording used capture mode '{Actual}' but coordination planned for '{Predicted}'. Desktop coordination for this recording may have been wider or narrower than needed.",
                    UiSymbols.Warning, actual, predictedMode);
            }
        }

        internal void CancelFromStdinMonitor(CancellationTokenSource linkedCts)
        {
            if (!_stdinMonitorStopped)
            {
                try { linkedCts.Cancel(); }
                catch (ObjectDisposedException) { }
            }
        }

        internal static string GetFramesDirectory(string outputPath) =>
            RecordingArtifactPublisher.GetFramesDirectory(outputPath);

        internal static string? DescribeAudioMode(RecordAudioMode mode) => mode switch
        {
            RecordAudioMode.App => AudioApp,
            RecordAudioMode.System => AudioSystem,
            _ => null,
        };
    }
}
