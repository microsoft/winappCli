// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Spectre.Console;
using System.Text;
using WinApp.Cli.Commands;
using WinApp.Cli.ExecutionTargets.GuestAgent;
using WinApp.Cli.ExecutionTargets.Abstractions;
using WinApp.Cli.ExecutionTargets.WindowsSandbox;
using WinApp.Cli.Helpers;
using WinApp.Cli.Models;
using WinApp.Cli.Services;
using WinApp.Cli.Services.DevTools;
using WinApp.Cli.Services.DevTools.Comments;
using WinApp.Cli.Telemetry;
using WinApp.Cli.Telemetry.Events;
using LogLevel = Microsoft.Extensions.Logging.LogLevel;

namespace WinApp.Cli;

internal static class Program
{
    internal static Task<int> Main(string[] args) => RunAsync(args);

    internal static async Task<int> RunAsync(string[] args, Action<IServiceCollection>? configureServices = null)
    {
        var framedStdout = args is [GuestDevToolsLaunchCommand.InternalVerb or GuestCommentRelayCommand.InternalVerb, ..];
        var originalOutput = Console.Out;
        var originalAnsi = framedStdout ? AnsiConsole.Console : null;
        var originalTelemetry = Environment.GetEnvironmentVariable(Telemetry.Telemetry.OptOutEnvironmentVariable);
        try
        {
            if (framedStdout)
            {
                // The helpers write frames through OpenStandardOutput; ordinary text must never share that handle.
                Console.SetOut(Console.Error);
                AnsiConsole.Console = AnsiConsole.Create(new AnsiConsoleSettings
                {
                    Out = new AnsiConsoleOutput(Console.Error), Ansi = AnsiSupport.No, Interactive = InteractionSupport.No,
                });
                Environment.SetEnvironmentVariable(Telemetry.Telemetry.OptOutEnvironmentVariable, "1");
            }
            else if (Console.IsErrorRedirected && !Console.IsInputRedirected && !Console.IsOutputRedirected)
            {
                // Spectre.Console treats a redirected stderr as non-interactive, which would make
                // `winapp init 2>errors.log` skip its prompts. Prompts only use stdin and stdout.
                AnsiConsole.Profile.Capabilities.Interactive = true;
            }
            return await RunCoreAsync(args, framedStdout, configureServices).ConfigureAwait(false);
        }
        finally
        {
            if (framedStdout)
            {
                Console.SetOut(originalOutput);
                AnsiConsole.Console = originalAnsi!;
                Environment.SetEnvironmentVariable(Telemetry.Telemetry.OptOutEnvironmentVariable, originalTelemetry);
            }
        }
    }

    private static async Task<int> RunCoreAsync(string[] args, bool framedStdout, Action<IServiceCollection>? configureServices)
    {
        if (args.Length > 0 && args[0] == XamlDiagnosticsInjector.InternalVerb)
        {
            return XamlDiagnosticsInjector.RunWorker(args);
        }

        if (args.Length > 0 && args[0] == Services.Performance.PerfCaptureWorker.InternalVerb)
        {
            return await Services.Performance.PerfCaptureWorker.RunAsync(args);
        }

        // Hidden internal verb: the WinUI DbgEng triage pass runs in this isolated child process so
        // its modern dbgeng.dll is not poisoned by the system32 dbghelp.dll the parent already loaded.
        // Intercept before any host/service setup to keep the loader state clean and output noise-free.
        if (args.Length > 0 && args[0] == Services.XamlTriageRunner.InternalVerb)
        {
            return Services.XamlTriageRunner.Run(args);
        }

        // Nothing after the profiler verb belongs to WinApp, including --help and --json.
        string[]? profilerArgs = null;
        var profilerIndex = ProfilerCommand.FindVerb(args);
        if (profilerIndex >= 0)
        {
            profilerArgs = args[(profilerIndex + 1)..];
            // WinApp declares logging options on individual commands. Parse only the host prefix.
            args = [ProfilerCommand.Verb, .. args[..profilerIndex]];
        }
        else
        {
            ConfigureConsoleEncoding(static () =>
            {
                Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
                Console.InputEncoding = Encoding.UTF8;
            });
        }

        var loggingMode = ResolveLoggingMode(args);
        if (loggingMode.ConflictError is not null)
        {
            Console.Error.WriteLine(loggingMode.ConflictError);
            return 1;
        }

        var minimumLogLevel = loggingMode.MinimumLevel;
        bool quiet = loggingMode.Quiet;
        bool json = loggingMode.Json;

        // Check if --cli-schema is specified - this outputs machine-readable JSON
        // and should not display any interactive messages like first-run notices
        bool isCliSchemaMode = GlobalOptionPreScan.IsFlagPresent(
            args, WinAppRootCommand.CliSchemaOption.Name, []);

        // Check if this is a completion request - completions must be fast and silent
        bool isCompleteMode = args.Length > 0 && args[0] == "complete";

        var services = new ServiceCollection()
            .ConfigureServices()
            .ConfigureCommands()
            .AddLogging(b =>
            {
                b.ClearProviders();
                b.AddTextWriterLogger(Console.Out, Console.Error);
                b.SetMinimumLevel(minimumLogLevel);
            });

        configureServices?.Invoke(services);
        using var serviceProvider = services.BuildServiceProvider();

        var rootCommand = serviceProvider.GetRequiredService<WinAppRootCommand>();
        System.CommandLine.ParseResult? parseResult = null;

        if (args.Length > 0)
        {
            if (profilerArgs is not null)
            {
                var profiler = serviceProvider.GetRequiredService<ProfilerCommand>();
                profiler.BindInvocation(profilerArgs, () => serviceProvider.GetRequiredService<ProfilerToolCache>());
            }
            parseResult = rootCommand.Parse(args, WinAppParserConfiguration.Default);

            if (!framedStdout && parseResult.CommandResult.Command is GuestDevToolsLaunchCommand or GuestCommentRelayCommand)
            {
                Console.Error.WriteLine("A framed guest helper must be the first argument; place its options after the helper name.");
                return 1;
            }

            // Infrastructure processes are not separate user invocations. Set this before any
            // telemetry instance is created; descendants inherit the winapp-only opt-out.
            if (parseResult.CommandResult.Command is GuestAgentCommand)
            {
                Environment.SetEnvironmentVariable(Telemetry.Telemetry.OptOutEnvironmentVariable, "1");
            }

            // Set WINAPP_CLI_CALLER env var from --caller option so telemetry and update checks can use it
            var caller = parseResult.GetValue(WinAppRootCommand.CallerOption);
            if (!string.IsNullOrWhiteSpace(caller))
            {
                Environment.SetEnvironmentVariable("WINAPP_CLI_CALLER", caller);
            }

            // Reject an invalid '='-attached value on ANY boolean option reachable by the selected
            // command — a global flag like --json=bogus or a command flag like --eraser=bogus.
            // System.CommandLine silently coerces such a value to TRUE with no parse error, which
            // would (a) silently enable a flag the user never set (e.g. the pen eraser) and (b) for
            // --json leave logging un-suppressed, so the human ❌ line and the JSON envelope BOTH hit
            // stderr and corrupt machine-readable output. Fail fast HERE — before the first-run /
            // update notice can print anything (M1) — with a single clean invalid_arguments error,
            // mirroring how the parser already rejects other malformed values (e.g. --pressure nope).
            if (TryFindInvalidBooleanOption(parseResult, args, out var invalidBoolOption, out var invalidBoolValue))
            {
                var message =
                    $"Cannot parse argument '{invalidBoolValue}' for option '{invalidBoolOption}' as expected type 'System.Boolean'.";
                if (IsNewCommandJson(parseResult))
                {
                    // `new` owns a bespoke NewCommandResult envelope; emit it (and use its
                    // invalid-argument exit code) so machine callers get structured output here too.
                    NewCommand.EmitParseErrorJson(message);
                    return NewCommand.ExitInvalidArgs;
                }
                if (ResolveEffectiveJson(parseResult) && RunCommand.IsProfileInvocation(parseResult))
                {
                    RunCommand.EmitProfileParseError(message);
                }
                else if (ResolveEffectiveJson(parseResult) && PerfCommand.IsDescendant(parseResult))
                {
                    PerfCommand.EmitError(true, "invalid_arguments", message);
                }
                else if (ResolveEffectiveJson(parseResult) && IsUiDescendant(parseResult))
                {
                    UiJsonError.Emit(true, UiJsonError.CodeInvalidArguments, message);
                }
                else if (ResolveEffectiveJson(parseResult) && TryEmitCommandJsonError(parseResult, message)) { }
                else if (ResolveEffectiveJson(parseResult) && IsFlatJsonErrorCommand(parseResult))
                {
                    EmitFlatJsonError(message);
                }
                else if (ResolveEffectiveJson(parseResult) && IsTargetDescendant(parseResult))
                {
                    TargetOutput.RejectCommandLine(message);
                }
                else
                {
                    Console.Error.WriteLine(message);
                }

                return 1;
            }

            if (profilerArgs is not null && parseResult.CommandResult.Command is ProfilerCommand)
            {
                if (parseResult.Errors.Count != 0 || !ExecutionTargetSelection.IsCommandInvocation(parseResult))
                {
                    return await parseResult.InvokeAsync();
                }
                if (ExecutionTargetSelection.Validate(parseResult) is { } error)
                {
                    Console.Error.WriteLine(error.Message);
                    return TargetOutput.InvalidCommandLineExitCode;
                }
                // The profiler owns console cancellation after launch. Do not apply WinApp's
                // invocation timeout, telemetry, update checks or result formatting to this child.
                return await ((System.CommandLine.Invocation.AsynchronousCommandLineAction)parseResult.Action!).InvokeAsync(parseResult);
            }

            // `winapp ui <unknown>` (and `devtools`) fails before anything else, even with --help or --on:
            // help is a terminating action, so the command line parses cleanly and would otherwise print the
            // group help with exit 0, or route a command that does not exist to another target.
            if (UnknownGroupCommand.Find(parseResult) is { } unknownCommand)
            {
                var group = parseResult.CommandResult.Command;
                var suggestions = UnknownGroupCommand.Suggest(unknownCommand, group);
                if (ResolveEffectiveJson(parseResult) && IsUiDescendant(parseResult))
                {
                    UiJsonError.Emit(true, UiJsonError.CodeInvalidArguments, UnknownGroupCommand.Message(unknownCommand),
                        recoveryHint: UnknownGroupCommand.RecoveryHint(group), suggestions: suggestions);
                }
                else if (ResolveEffectiveJson(parseResult))
                {
                    EmitDevToolsJsonError(parseResult,
                        UnknownGroupCommand.Message(unknownCommand) + UnknownGroupCommand.DidYouMean(suggestions) + " " +
                        UnknownGroupCommand.RecoveryHint(group), "unknown-command");
                }
                else
                {
                    UnknownGroupCommand.WriteText(Console.Error, unknownCommand, suggestions, group);
                }

                return 1;
            }
        }

        // Skip first-run notice for machine-readable output modes and completions
        var didShowFirstRunNotice = false;
        if (!framedStdout && !isCliSchemaMode && !isCompleteMode && !json)
        {
            var firstRunService = serviceProvider.GetRequiredService<IFirstRunService>();
            didShowFirstRunNotice = firstRunService.CheckAndDisplayFirstRunNotice();

            // Check for CLI updates — shows cached notice instantly (no network),
            // and starts a background refresh if the cache is stale (fire-and-forget).
            if (!quiet)
            {
                var updateNotificationService = serviceProvider.GetRequiredService<IUpdateNotificationService>();
                updateNotificationService.CheckAndNotify();
            }
        }

        // If no arguments provided, display banner and show help
        if (args.Length == 0)
        {
            if (!didShowFirstRunNotice)
            {
                BannerHelper.DisplayBanner();
            }

            // Show help by invoking with --help
            await rootCommand.Parse(["--help"], WinAppParserConfiguration.Default).InvokeAsync();
            return 0;
        }

        var parsedArgs = parseResult!;

        // Derive the effective JSON mode from the SELECTED command's PARSED --json value (M1).
        // The pre-scan (json) is value-aware but still a heuristic; the parsed value is the truth.
        // Reading the parsed bool works even when a different option (e.g. --pressure) failed parse.
        bool effectiveJson = ResolveEffectiveJson(parsedArgs);

        // Catch single-dash typos like "-app" before invocation so the user gets a clear
        // "Did you mean --app?" message instead of System.CommandLine's confusing
        // "Unrecognized command or argument" pointing at the wrong token (issue #467).
        // Only run when parsing already failed — otherwise a command that legitimately
        // accepts a "-foo"-shaped positional value would get a false-positive typo error.
        if (parsedArgs.Errors.Count > 0)
        {
            if (effectiveJson && (PerfCommand.IsDescendant(parsedArgs) || RunCommand.IsProfileInvocation(parsedArgs)))
            {
                return await RunWithTelemetryAsync(parsedArgs, isCompleteMode,
                    () => Task.FromResult(1), CommandInvokedEvent.Log, CommandCompletedEvent.Log);
            }
            var typo = OptionTypoValidator.FindLikelyLongOptionTypo(args, parsedArgs);
            if (typo is not null)
            {
                var suggested = "-" + typo;
                var typoMessage = $"Unknown option '{typo}'. Did you mean '{suggested}'?";
                if (IsNewCommandJson(parsedArgs))
                {
                    // Route `new --json` typo failures through its structured envelope with paired
                    // telemetry, mirroring the ui branch below and the main parse-error bridge.
                    if (!isCompleteMode)
                    {
                        CommandInvokedEvent.Log(parsedArgs.CommandResult);
                    }
                    NewCommand.EmitParseErrorJson(typoMessage);
                    if (!isCompleteMode)
                    {
                        CommandCompletedEvent.Log(parsedArgs.CommandResult, NewCommand.ExitInvalidArgs);
                    }
                    return NewCommand.ExitInvalidArgs;
                }
                if (effectiveJson && TryEmitCommandJsonError(parsedArgs, typoMessage))
                {
                    if (!isCompleteMode)
                    {
                        CommandInvokedEvent.Log(parsedArgs.CommandResult);
                    }
                    if (!isCompleteMode) { CommandCompletedEvent.Log(parsedArgs.CommandResult, 1); }
                }
                else if (effectiveJson && IsUiDescendant(parsedArgs))
                {
                    // Gate on IsUiDescendant so that non-ui commands (e.g. cert info) fall through
                    // to default error handling instead of receiving the nested UI schema (M2).
                    if (!isCompleteMode)
                    {
                        CommandInvokedEvent.Log(parsedArgs.CommandResult);
                    }
                    UiJsonError.Emit(true, UiJsonError.CodeInvalidArguments, typoMessage);
                    if (!isCompleteMode)
                    {
                        CommandCompletedEvent.Log(parsedArgs.CommandResult, 1);
                    }
                }
                else if (effectiveJson && IsFlatJsonErrorCommand(parsedArgs))
                {
                    // Discovery commands emit all their JSON (results and errors) on stdout as a flat
                    // {"error":"..."} object — keep parser-level failures on that same contract.
                    if (!isCompleteMode)
                    {
                        CommandInvokedEvent.Log(parsedArgs.CommandResult);
                    }
                    EmitFlatJsonError($"Unknown option '{typo}'. Did you mean '{suggested}'?");
                    if (!isCompleteMode)
                    {
                        CommandCompletedEvent.Log(parsedArgs.CommandResult, 1);
                    }
                }
                else if (effectiveJson && IsTargetDescendant(parsedArgs))
                {
                    if (!isCompleteMode)
                    {
                        CommandInvokedEvent.Log(parsedArgs.CommandResult);
                    }
                    TargetOutput.RejectCommandLine(typoMessage);
                    if (!isCompleteMode)
                    {
                        CommandCompletedEvent.Log(parsedArgs.CommandResult, 1);
                    }
                }
                else
                {
                    Console.Error.WriteLine(typoMessage);
                    Console.Error.WriteLine(
                        "(Single-dash flags are reserved for short aliases like '-a'. Long options use a double dash.)");
                }
                return 1;
            }
        }

        return await RunWithTelemetryAsync(parsedArgs, isCompleteMode || framedStdout, () =>
        {
            // --help and --cli-schema describe the command; they never execute it, so they run here
            // regardless of --on rather than validating or preparing a target just to print text.
            if (IsDescriptiveAction(parsedArgs))
            {
                return parsedArgs.InvokeAsync();
            }

            // Target selection is settled before anything else, and settled for every command.
            // A command that cannot honour --on says so, and a selector that names nothing usable
            // fails here — never silently on this desktop, which is the one outcome the option
            // exists to prevent.
            var selectionError = ExecutionTargetSelection.Validate(parsedArgs);
            var targetsSandbox = selectionError is null && parsedArgs.Errors.Count == 0 &&
                ExecutionTargetSelection.TargetsSandbox(parsedArgs);
            SandboxExpectation? expectation = null;
            if (targetsSandbox)
            {
                try
                {
                    expectation = SandboxExpectation.Resolve(
                        ExecutionTargetSelection.RawExpectation(parsedArgs), Environment.GetEnvironmentVariable);
                }
                catch (ExecutionTargetException ex)
                {
                    selectionError = ex.Error;
                }
            }

            if (selectionError is not null)
            {
                if (effectiveJson && TryEmitCommandJsonError(parsedArgs, selectionError.Message))
                {
                    return Task.FromResult(TargetOutput.InvalidCommandLineExitCode);
                }
                return Task.FromResult(TargetOutput.RejectSelection(
                    serviceProvider.GetRequiredService<IAnsiConsole>(), effectiveJson, selectionError));
            }

            if (targetsSandbox)
            {
                serviceProvider.GetRequiredService<WindowsSandboxLifecycle>().GetExpectation = () => expectation;
            }

            // System.CommandLine binds an unrecognised option to a nearby optional positional rather
            // than failing, so `--onn=sandbox` would become a UI element selector and the command
            // would run here and report success. Rejected before dispatch for every command except
            // `run`, whose own handler already reports the same mistake with the passthrough advice
            // its `--` separator needs and in its own --json shape.
            if (parsedArgs.CommandResult.Command is not RunCommand &&
                WindowsCommandLine.FindOptionLikePositionals(parsedArgs) is { Count: > 0 } stray)
            {
                return Task.FromResult(RejectOptionLikePositionals(parsedArgs, stray, effectiveJson));
            }

            // One pre-dispatch interception, before any local UI service runs. A command the user
            // sent to another target must not perform UI Automation, window discovery, capture, or
            // input injection on this desktop, and the only way to guarantee that for every verb is
            // to divert before the handler exists.
            //
            // Only for a command line that actually parsed. Routing a broken one first means
            // `winapp ui inspect --on sandbox --depth notanumber` boots a Sandbox, spends minutes
            // preparing it, and then reports a transport failure that never mentions `--depth` —
            // and leaves the Sandbox running. The ordinary parse-error path is both faster and
            // truthful, and it runs on this machine only because it runs nothing at all.
            if (GuestCommentContext.TryActivateGuestContext(parsedArgs, serviceProvider, effectiveJson) is { } guestContextExitCode)
            {
                return Task.FromResult(guestContextExitCode);
            }

            if (ExecutionTargetDevToolsRouter.ShouldRoute(parsedArgs))
            {
                return serviceProvider.GetRequiredService<ExecutionTargetDevToolsRouter>()
                    .RouteAsync(parsedArgs, CancellationToken.None, Console.Out);
            }

            if (parsedArgs.Errors.Count == 0 && ExecutionTargetUiRouter.ShouldRoute(parsedArgs))
            {
                var router = serviceProvider.GetRequiredService<ExecutionTargetUiRouter>();
                return router.RouteAsync(
                    args,
                    TargetUiRequirements.For(parsedArgs),
                    effectiveJson,
                    CancellationToken.None);
            }

            if (parsedArgs.Action is System.CommandLine.Invocation.ParseErrorAction parseError
                && parsedArgs.CommandResult.Command is not System.CommandLine.RootCommand
                && parsedArgs.CommandResult.Command.Subcommands.Count == 0)
            {
                // The error names the mistake; the full command help after it would bury that
                // error, so point at --help instead. A bare command group keeps its help:
                // that is how people discover the commands.
                parseError.ShowHelp = false;
                return InvokeWithHelpPointerAsync(parsedArgs);
            }

            // A local run or ui command on a desktop the user cannot see is legal but surprising:
            // the app it launches, or the windows it looks for, are on that hidden desktop. Said on
            // standard error, so --json output on standard output stays unchanged. `ui --json`
            // promises machine-readable standard error (error envelopes, record events), so a plain
            // line is printed there only for `run`, whose --json standard error already carries
            // build output.
            var isUiCommand = IsUiDescendant(parsedArgs);
            if (ExecutionTargetSelection.IsCommandInvocation(parsedArgs) &&
                (parsedArgs.CommandResult.Command is RunCommand || isUiCommand) &&
                !targetsSandbox &&
                !(effectiveJson && isUiCommand) &&
                !parsedArgs.GetValue(WinAppRootCommand.QuietOption) &&
                UserDesktop.HiddenDesktopWarning(uiCommand: isUiCommand) is { } hiddenDesktopWarning)
            {
                Console.Error.WriteLine(hiddenDesktopWarning);
            }

            return InvokeCommandAsync();

            async Task<int> InvokeCommandAsync()
            {
                var result = effectiveJson && IsDescendantOf(parsedArgs, "devtools")
                    ? await parsedArgs.InvokeAsync(new System.CommandLine.InvocationConfiguration
                    {
                        EnableDefaultExceptionHandler = false,
                    })
                    : await parsedArgs.InvokeAsync();
                if (!effectiveJson && IsUiDescendant(parsedArgs) && ExecutionTargetSelection.IsCommandInvocation(parsedArgs) &&
                    !parsedArgs.GetValue(WinAppRootCommand.QuietOption))
                {
                    DevToolsUiTip.WriteIfApplies(parsedArgs, Console.Error);
                }
                return serviceProvider.GetRequiredService<ExecutionTargets.GuestAgent.GuestCommentContext>()
                    .ClassifyWriterResult(result);
            }
        });
    }

    internal static bool IsDescriptiveAction(System.CommandLine.ParseResult parsedArgs) =>
        parsedArgs.Errors.Count == 0 &&
        parsedArgs.Action is { Terminating: true } action &&
        action != parsedArgs.CommandResult.Command.Action;

    private static async Task<int> InvokeWithHelpPointerAsync(System.CommandLine.ParseResult parsedArgs)
    {
        var exitCode = await parsedArgs.InvokeAsync();
        WriteHelpPointer(parsedArgs);
        return exitCode;
    }

    private static void WriteHelpPointer(System.CommandLine.ParseResult parsedArgs)
    {
        var names = new List<string>();
        for (var command = parsedArgs.CommandResult.Command; command is not null and not System.CommandLine.RootCommand;
            command = command.Parents.OfType<System.CommandLine.Command>().FirstOrDefault())
        {
            names.Insert(0, command.Name);
        }
        var path = string.Join(" ", names);
        parsedArgs.InvocationConfiguration.Error.WriteLine($"Run 'winapp {path} --help' for usage.");
    }

    /// <summary>
    /// Reports positional values that were really misspelt options, and returns the exit code.
    /// </summary>
    /// <remarks>
    /// Rendered in whichever error shape the invoked command promises, so a <c>--json</c> caller
    /// still gets a parseable document rather than a bare line on stderr.
    /// </remarks>
    private static int RejectOptionLikePositionals(
        System.CommandLine.ParseResult parsedArgs,
        IReadOnlyList<string> stray,
        bool effectiveJson)
    {
        var message = stray.Count == 1
            ? $"Unrecognized option '{stray[0]}'."
            : $"Unrecognized options: {string.Join(", ", stray.Select(token => $"'{token}'"))}.";

        var advice = "Check the spelling, or put the value after '--' if it really is an argument.";

        if (effectiveJson && TryEmitCommandJsonError(parsedArgs, $"{message} {advice}"))
        {
        }
        else if (effectiveJson && IsUiDescendant(parsedArgs))
        {
            UiJsonError.Emit(true, UiJsonError.CodeInvalidArguments, $"{message} {advice}");
        }
        else if (effectiveJson && IsFlatJsonErrorCommand(parsedArgs))
        {
            EmitFlatJsonError($"{message} {advice}");
        }
        else if (effectiveJson && IsTargetDescendant(parsedArgs))
        {
            TargetOutput.RejectCommandLine($"{message} {advice}");
        }
        else
        {
            Console.Error.WriteLine(message);
            Console.Error.WriteLine(advice);
        }

        // The same code every other malformed winapp command line returns. This is a parse mistake,
        // not a failure to reach a target, and conflating the two would make an unknown option look
        // like an unavailable machine. The in-app comment writer gets the code its other parse errors use.
        return parsedArgs.GetValue(WinAppRootCommand.GuestCommentsOption) is not null ? 2 : TargetOutput.InvalidCommandLineExitCode;
    }

    /// <summary>
    /// Applies the given console-encoding mutation, swallowing the platform exception that occurs
    /// when the standard stream encoding cannot be changed (e.g. redirected or unsupported handles).
    /// UTF-8 I/O is a best-effort nicety, so a failure here must never abort startup.
    /// </summary>
    internal static void ConfigureConsoleEncoding(Action apply)
    {
        try
        {
            apply();
        }
        catch
        {
            // ignore
        }
    }

    /// <summary>
    /// Runs the parsed command via <paramref name="invoke"/>, emitting command-invoked/-completed
    /// telemetry (unless in completion mode) and converting any unhandled exception into a logged
    /// error plus exit code 1. The <paramref name="invoke"/> seam lets tests exercise both the
    /// success and top-level-failure paths without needing a real, throwing command.
    /// </summary>
    internal static Task<int> RunWithTelemetryAsync(
        System.CommandLine.ParseResult parsedArgs, bool isCompleteMode, Func<Task<int>> invoke) =>
        RunWithTelemetryAsync(parsedArgs, isCompleteMode, invoke, CommandInvokedEvent.Log, CommandCompletedEvent.Log);

    /// <summary>
    /// Core of <see cref="RunWithTelemetryAsync(System.CommandLine.ParseResult, bool, Func{Task{int}})"/>
    /// with the telemetry sinks injected. <paramref name="logCommandInvoked"/> and
    /// <paramref name="logCommandCompleted"/> default (via the public overload) to the production
    /// <see cref="CommandInvokedEvent.Log"/>/<see cref="CommandCompletedEvent.Log"/> events; the seam
    /// lets tests assert that the invoked/completed events fire around the invocation — in order, with
    /// the parsed command result and real exit code, and only when not in completion mode.
    /// </summary>
    internal static async Task<int> RunWithTelemetryAsync(
        System.CommandLine.ParseResult parsedArgs, bool isCompleteMode, Func<Task<int>> invoke,
        Action<System.CommandLine.Parsing.CommandResult> logCommandInvoked,
        Action<System.CommandLine.Parsing.CommandResult, int> logCommandCompleted)
    {
        try
        {
            // Start a correlation scope so the CommandInvoked/CommandCompleted events and any
            // command-specific event a handler emits (e.g. NewCommand_Event) share one
            // relatedActivityId for this invocation.
            TelemetryCorrelation.Begin();

            // Open the coordination scope in the same async flow that reads it below. A `winapp ui`
            // command sets its cooperative-turn summary from deep inside invoke(), and
            // CommandCompletedEvent picks it up here (issue #764).
            Services.InteractiveDesktop.UiCoordinationTelemetryScope.Begin();
            Services.DevTools.DevToolsRunTelemetryScope.Begin();

            if (!isCompleteMode)
            {
                logCommandInvoked(parsedArgs.CommandResult);
            }

            bool effectiveJson = ResolveEffectiveJson(parsedArgs);
            bool hasParseError = parsedArgs.Errors.Count > 0
                && parsedArgs.Action is System.CommandLine.Invocation.ParseErrorAction;
            if (effectiveJson && hasParseError && parsedArgs.CommandResult.Command is RunCommand)
            {
                var errorMsg = EnumOption.TryFormatMissingValueError(parsedArgs)
                    ?? string.Join("; ", parsedArgs.Errors.Select(e => e.Message));
                Console.Out.WriteLine(System.Text.Json.JsonSerializer.Serialize(new RunCommandResult { Error = errorMsg },
                    RunCommandJsonContext.Output.RunCommandResult));
                if (!isCompleteMode)
                {
                    logCommandCompleted(parsedArgs.CommandResult, 1);
                }
                return 1;
            }
            if (effectiveJson && parsedArgs.Errors.Count > 0 && PerfCommand.IsDescendant(parsedArgs))
            {
                PerfCommand.EmitError(true, "invalid_arguments", string.Join("; ", parsedArgs.Errors.Select(e => e.Message)));
                if (!isCompleteMode)
                {
                    logCommandCompleted(parsedArgs.CommandResult, 1);
                }
                return 1;
            }

            // `config` needs a known setting and value; name what's allowed in one line
            // instead of printing the whole help.
            if (parsedArgs.Errors.Count > 0 && ConfigCommand.ParseError(parsedArgs) is { } configError)
            {
                if (effectiveJson)
                {
                    ConfigCommand.WriteJsonError(Console.Out, configError);
                }
                else
                {
                    Console.Error.WriteLine($"{UiSymbols.Error} {configError}");
                }
                if (!isCompleteMode)
                {
                    logCommandCompleted(parsedArgs.CommandResult, 1);
                }
                return 1;
            }
            if (hasParseError && !effectiveJson && EnumOption.TryFormatMissingValueError(parsedArgs) is { } missingEnumError)
            {
                parsedArgs.InvocationConfiguration.Error.WriteLine(missingEnumError);
                WriteHelpPointer(parsedArgs);
                if (!isCompleteMode)
                {
                    logCommandCompleted(parsedArgs.CommandResult, 1);
                }
                return 1;
            }

            if (effectiveJson && parsedArgs.Errors.Count > 0 && IsDescendantOf(parsedArgs, "devtools"))
            {
                EmitDevToolsJsonError(parsedArgs, string.Join("; ", parsedArgs.Errors.Select(e => e.Message)));
                var exitCode = parsedArgs.GetValue(WinAppRootCommand.GuestCommentsOption) is not null ? 2 : 1;
                if (!isCompleteMode)
                {
                    logCommandCompleted(parsedArgs.CommandResult, exitCode);
                }
                return exitCode;
            }

            // Parse-error → JSON bridge: activated only when the SELECTED command exposes --json,
            // its parsed value is true (effectiveJson), AND the command is a ui descendant (M3).
            // Non-ui commands (e.g. cert info) use a flat {"error":"..."} schema — do not impose
            // the UI nested contract on them; let SCL's default parse-error handling run instead.
            // M3: emit CommandCompletedEvent before the early return to keep telemetry paired.
            if (effectiveJson && parsedArgs.Errors.Count > 0 && IsUiDescendant(parsedArgs))
            {
                var errorMsg = string.Join("; ", parsedArgs.Errors.Select(e => e.Message));
                UiJsonError.Emit(true, UiJsonError.CodeInvalidArguments, errorMsg);
                if (!isCompleteMode)
                {
                    logCommandCompleted(parsedArgs.CommandResult, 1);
                }
                return 1;
            }

            // Parse-error → JSON bridge for `winapp new`: it owns a bespoke NewCommandResult schema
            // (not the ui error envelope), so a parse failure like `--template bogus --json` must be
            // reported in that shape rather than falling through to SCL's help/error text on stdout.
            // Return ExitInvalidArgs (2) — the same code the handler uses for invalid names/versions —
            // so agents can branch on the invalid-argument stage regardless of where it was caught.
            if (effectiveJson && parsedArgs.Errors.Count > 0
                && parsedArgs.CommandResult.Command.Name == "new")
            {
                var errorMsg = string.Join("; ", parsedArgs.Errors.Select(e => e.Message));
                NewCommand.EmitParseErrorJson(errorMsg);
                if (!isCompleteMode)
                {
                    logCommandCompleted(parsedArgs.CommandResult, NewCommand.ExitInvalidArgs);
                }
                return NewCommand.ExitInvalidArgs;
            }

            // Discovery parse-error → JSON bridge. find-ui and find-api both document a --json
            // contract (results and in-handler validation errors all emit JSON on stdout), but a
            // type/parser error such as `--max abc` fails before the handler runs, so
            // System.CommandLine would otherwise print human help text. Emit the same flat
            // {"error":"..."} object here so every --json path stays machine-readable (#719).
            if (effectiveJson && hasParseError && IsFlatJsonErrorCommand(parsedArgs))
            {
                var errorMsg = EnumOption.TryFormatMissingValueError(parsedArgs)
                    ?? string.Join("; ", parsedArgs.Errors.Select(e => e.Message));
                EmitFlatJsonError(errorMsg);
                if (!isCompleteMode)
                {
                    logCommandCompleted(parsedArgs.CommandResult, 1);
                }
                return 1;
            }

            // Parse-error → JSON bridge for the `target` verbs, which own their own error envelope
            // ({"error":{"code":...}} on stderr). Same reasoning as the ui bridge: a caller that
            // passed --json must never have to read human help text off stdout to find out that its
            // command line was wrong.
            if (effectiveJson && parsedArgs.Errors.Count > 0 && IsTargetDescendant(parsedArgs))
            {
                var errorMsg = string.Join("; ", parsedArgs.Errors.Select(e => e.Message));
                var exitCode = TargetOutput.RejectCommandLine(errorMsg);
                if (!isCompleteMode)
                {
                    logCommandCompleted(parsedArgs.CommandResult, exitCode);
                }
                return exitCode;
            }

            var returnCode = await invoke();

            if (!isCompleteMode)
            {
                logCommandCompleted(parsedArgs.CommandResult, returnCode);
            }

            return returnCode;
        }
        catch (Exception ex)
        {
            TelemetryFactory.Get<ITelemetry>().LogException(parsedArgs.CommandResult.Command.Name, ex);
            if (!ResolveEffectiveJson(parsedArgs) || !TryEmitCommandJsonError(
                parsedArgs,
                ex.Message,
                devToolsToken: ex is OperationCanceledException ? "cancelled" : "internal"))
            {
                Console.Error.WriteLine($"An unexpected error occurred: {ex.Message}");
            }
            return 1;
        }
    }

    /// <summary>
    /// Derives the effective JSON mode from the selected command's PARSED <c>--json</c> option.
    /// Reading the parsed value is reliable even when a different option caused a parse error,
    /// because System.CommandLine parses each option independently (M1).
    /// </summary>
    private static bool ResolveEffectiveJson(System.CommandLine.ParseResult parsedArgs)
    {
        // Only engage when the selected (innermost) command actually owns --json.
        var selectedCmd = parsedArgs.CommandResult.Command;
        if (!selectedCmd.Options.Contains(WinAppRootCommand.JsonOption))
        {
            return false;
        }
        try
        {
            return parsedArgs.GetValue(WinAppRootCommand.JsonOption);
        }
        catch
        {
            // If reading the parsed value fails for any reason, do not fire the bridge.
            return false;
        }
    }

    /// <summary>
    /// Returns <see langword="true"/> when the selected command is <c>new</c> with <c>--json</c> in
    /// effect. Callers use this to route an early parse failure (invalid boolean value, single-dash
    /// typo) through <see cref="NewCommand.EmitParseErrorJson(string, System.IO.TextWriter?)"/> and
    /// return <see cref="NewCommand.ExitInvalidArgs"/>, so <c>new --json</c> yields a machine-readable
    /// <c>NewCommandResult</c> — with the same invalid-argument exit code the handler uses — for
    /// EVERY parse error, not only those reaching the main bridge in <see cref="RunWithTelemetryAsync(System.CommandLine.ParseResult, bool, Func{Task{int}})"/>.
    /// </summary>
    private static bool IsNewCommandJson(System.CommandLine.ParseResult parseResult) =>
        ResolveEffectiveJson(parseResult) && parseResult.CommandResult.Command.Name == "new";

    /// <summary>
    /// Returns <see langword="true"/> when the selected command is the <c>ui</c> command
    /// or any of its descendants. Used to scope the parse-error JSON bridge to ui commands
    /// only, leaving non-ui commands (e.g. <c>cert info</c>) with their own flat error schema (M3).
    /// </summary>
    private static bool IsUiDescendant(System.CommandLine.ParseResult parseResult) => IsDescendantOf(parseResult, "ui");

    internal static bool IsDescendantOf(System.CommandLine.ParseResult parseResult, string name)
    {
        var cmd = parseResult.CommandResult.Command;
        while (cmd is not null)
        {
            if (cmd.Name == name)
            {
                return true;
            }
            cmd = cmd.Parents.OfType<System.CommandLine.Command>().FirstOrDefault();
        }
        return false;
    }

    /// <summary>
    /// Returns <see langword="true"/> when the selected command is one of the discovery commands
    /// that document a flat <c>{"error":"..."}</c> JSON contract — <c>ask</c>, <c>find-ui</c>, or <c>find-api</c>
    /// and any of its verbs. Used to route parser-level failures to that contract (#719) instead of
    /// System.CommandLine's human help text, mirroring the ui bridge above.
    /// </summary>
    internal static void EmitDevToolsJsonError(System.CommandLine.ParseResult parseResult, string message,
        string token = "invalid-arguments", TextWriter? output = null)
    {
        var payload = IsDescendantOf(parseResult, "comments")
            ? System.Text.Json.JsonSerializer.Serialize(new CommentResultPayload { Ok = false, Error = message },
                CommentsJsonContext.Output.CommentResultPayload)
            : IsDescendantOf(parseResult, "attach")
                ? System.Text.Json.JsonSerializer.Serialize(new DevToolsAttachPayload
                {
                    Ok = false,
                    Error = message,
                    Pid = parseResult.Errors.Count == 0 ? parseResult.GetValue(DevToolsAttachCommand.PidOption) : 0,
                }, DevToolsProtocolJsonContext.Default.DevToolsAttachPayload)
            : DevToolsJson.Error(0, message, token);
        (output ?? Console.Out).WriteLine(payload);
    }

    private static bool TryEmitCommandJsonError(
        System.CommandLine.ParseResult parseResult,
        string message,
        string? devToolsToken = null)
    {
        if (IsDescendantOf(parseResult, "devtools"))
        {
            EmitDevToolsJsonError(parseResult, message, devToolsToken ?? "invalid-arguments");
            return true;
        }
        return false;
    }

    private static bool IsFlatJsonErrorCommand(System.CommandLine.ParseResult parseResult)
    {
        var cmd = parseResult.CommandResult.Command;
        while (cmd is not null)
        {
            if (cmd is CertGenerateCommand || cmd.Name is "ask" or "find-ui" or "find-api")
            {
                return true;
            }
            cmd = cmd.Parents.OfType<System.CommandLine.Command>().FirstOrDefault();
        }
        return false;
    }

    /// <summary>
    /// Returns <see langword="true"/> when the selected command is <c>target</c> or one of its
    /// descendants, so a parse failure is reported in the target error envelope rather than as
    /// help text.
    /// </summary>
    private static bool IsTargetDescendant(System.CommandLine.ParseResult parseResult)
    {
        var cmd = parseResult.CommandResult.Command;
        while (cmd is not null)
        {
            if (cmd.Name == "target")
            {
                return true;
            }
            cmd = cmd.Parents.OfType<System.CommandLine.Command>().FirstOrDefault();
        }
        return false;
    }

    /// <summary>
    /// Writes a flat <c>{"error":"..."}</c> object to stdout — the same schema and sink
    /// <c>find-ui</c> and <c>find-api</c> use for in-handler errors — so a parse failure under
    /// <c>--json</c> stays machine-readable. stdout (not stderr) matches where those commands emit
    /// all their other JSON.
    /// </summary>
    private static void EmitFlatJsonError(string message)
    {
        var payload = System.Text.Json.JsonSerializer.Serialize(
            new JsonErrorOutput { Error = message },
            WinAppJsonContext.Default.JsonErrorOutput);
        Console.Out.WriteLine(payload);
    }

    /// <summary>
    /// Scans argv for an invalid <c>=</c>-attached value on any boolean option reachable by the
    /// selected command — the command's own <see cref="System.CommandLine.Option{T}"/> boolean
    /// options plus inherited/global ones on ancestor commands (e.g. <c>--json</c>/<c>--verbose</c>/
    /// <c>--quiet</c> on the root, or <c>--eraser</c> on <c>ui pen</c>). System.CommandLine silently
    /// coerces a non-boolean attached value (e.g. <c>--eraser=bogus</c>) to <see langword="true"/>;
    /// the caller uses this to reject it with a clean error instead (#600 H1/M1/M2).
    /// </summary>
    private static bool TryFindInvalidBooleanOption(
        System.CommandLine.ParseResult parseResult,
        string[] args,
        out string optionName,
        out string invalidValue)
    {
        optionName = string.Empty;
        invalidValue = string.Empty;

        // Walk the selected command up through its ancestors so both command-level bool options
        // and inherited/global ones are covered. Dedupe by name in case an option appears twice.
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var cmd = parseResult.CommandResult.Command;
        while (cmd is not null)
        {
            foreach (var option in cmd.Options)
            {
                if (option is not System.CommandLine.Option<bool>)
                {
                    continue;
                }
                if (!seen.Add(option.Name))
                {
                    continue;
                }
                if (GlobalOptionPreScan.TryFindInvalidBooleanValue(args, option.Name, option.Aliases, out var badValue))
                {
                    optionName = option.Name;
                    invalidValue = badValue;
                    return true;
                }
            }

            cmd = cmd.Parents.OfType<System.CommandLine.Command>().FirstOrDefault();
        }

        return false;
    }

    /// <summary>
    /// The global logging mode resolved from argv: the minimum log level plus the individual
    /// <c>--quiet</c>/<c>--verbose</c>/<c>--json</c> flags, and a non-null <see cref="ConflictError"/>
    /// message when a mutually-exclusive combination was requested.
    /// </summary>
    internal readonly record struct LoggingMode(LogLevel MinimumLevel, bool Quiet, bool Verbose, bool Json, string? ConflictError);

    /// <summary>
    /// Pre-scans argv for the global logging-mode flags and resolves the effective
    /// <see cref="LoggingMode"/>. The scan (via <see cref="GlobalOptionPreScan"/>) stops at the first
    /// standalone <c>--</c> separator so passthrough payload (e.g. <c>winapp run . -- --json</c>) is
    /// not misread as a winapp global flag. Extracted from <see cref="Main"/> so the flag precedence
    /// and mutual-exclusion rules are unit testable without invoking the full entrypoint.
    /// </summary>
    internal static LoggingMode ResolveLoggingMode(string[] args)
    {
        var minimumLogLevel = LogLevel.Information;
        bool quiet = false;
        bool verbose = false;
        bool json = false;

        verbose = GlobalOptionPreScan.GetBooleanFlagValue(args, WinAppRootCommand.VerboseOption.Name, WinAppRootCommand.VerboseOption.Aliases);
        if (verbose)
        {
            minimumLogLevel = LogLevel.Debug;
        }
        quiet = GlobalOptionPreScan.GetBooleanFlagValue(args, WinAppRootCommand.QuietOption.Name, WinAppRootCommand.QuietOption.Aliases);
        if (quiet)
        {
            minimumLogLevel = LogLevel.Warning;
        }
        json = GlobalOptionPreScan.GetBooleanFlagValue(args, WinAppRootCommand.JsonOption.Name, WinAppRootCommand.JsonOption.Aliases);
        if (json)
        {
            minimumLogLevel = LogLevel.None;
        }

        string? conflictError = null;
        if (quiet && verbose)
        {
            conflictError = "Cannot specify both --quiet and --verbose options together.";
        }
        else if (quiet && json)
        {
            conflictError = "Cannot specify both --quiet and --json options together.";
        }
        else if (verbose && json)
        {
            conflictError = "Cannot specify both --verbose and --json options together.";
        }

        return new LoggingMode(minimumLogLevel, quiet, verbose, json, conflictError);
    }
}
