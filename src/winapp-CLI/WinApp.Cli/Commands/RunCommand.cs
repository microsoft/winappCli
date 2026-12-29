// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using Microsoft.Extensions.Logging;
using Spectre.Console;
using System.CommandLine;
using System.CommandLine.Invocation;
using System.CommandLine.Parsing;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using WinApp.Cli.ExecutionTargets.Abstractions;
using WinApp.Cli.ExecutionTargets.Orchestration;
using WinApp.Cli.Helpers;
using WinApp.Cli.Models;
using WinApp.Cli.Services;
using WinApp.Cli.Services.DevTools;
using WinApp.Cli.Services.Performance;
using WinApp.Cli.Telemetry.Events;

namespace WinApp.Cli.Commands;

internal partial class RunCommand : Command, IShortDescription, ITargetAwareCommand, ICompactHelpCommand
{
    public string ShortDescription => "Run an app from a project, .cs file, or folder";

    string? ICompactHelpCommand.Usage => "winapp run [<input>] [options] [-- <app args>]";

    IReadOnlyList<(string Command, string Description)> ICompactHelpCommand.Examples { get; } =
    [
        ("winapp run .", "build and launch"),
        ("winapp run <build-folder>", "launch a build output folder"),
        ("winapp run app.cs", "run a .NET file-based app"),
        ("winapp run . --debug-output", "show debug output and crash details"),
        ("winapp run . --detach", "launch and return to the prompt"),
        ("winapp run . -- --my-flag value", "pass arguments to the app"),
        ("winapp run . --profile <folder>", "record layout and rendering timings"),
        ("winapp perf analyze <folder>", "see what was slow"),
    ];

    IReadOnlyList<(string Heading, Option[] Options)> ICompactHelpCommand.OptionGroups =>
    [
        ("Build (project and .cs input)",
            [ConfigurationOption, ArchOption, RuntimeOption, FrameworkOption, ProjectOption, PropertyOption, AotOption, NoBuildOption, NoRestoreOption]),
        ("Launch",
            [DetachOption, ArgsOption, WithAliasOption, WithoutAliasOption, NoLaunchOption, CleanOption, UnregisterOnExitOption, UniqueIdentityOption, ExecutionTargetSelection.ExpectSandboxOption]),
        ("Package layout",
            [ManifestOption, ExecutableOption, OutputAppXDirectoryOption]),
        ("Debug and profile",
            [DebugOutputOption, SymbolsOption, DevToolsOption, WatchOption, ProfileOption, ProfileModeOption, ProfileDurationOption, ProfileSizeOption, WinAppRootCommand.JsonOption]),
    ];

    public static Argument<FileSystemInfo> InputArgument { get; }
    public static Option<FileInfo> ManifestOption { get; }
    public static Option<DirectoryInfo?> OutputAppXDirectoryOption { get; }
    public static Option<DirectoryInfo?> ManagedAppXDirectoryOption { get; }
    public static Option<string> ArgsOption { get; }
    public static Option<bool> NoLaunchOption { get; }
    public static Option<bool> WithAliasOption { get; }
    public static Option<bool> WithoutAliasOption { get; }
    public static Option<bool> DebugOutputOption { get; }
    public static Option<bool> UnregisterOnExitOption { get; }
    public static Option<bool> DetachOption { get; }
    public static Option<bool> CleanOption { get; }
    public static Option<bool> UniqueIdentityOption { get; }
    public static Option<bool> SymbolsOption { get; }
    public static Option<string?> ExecutableOption { get; }

    // Project-mode build options. Additive and inert in folder mode.
    public static Option<string> ConfigurationOption { get; }
    public static Option<string?> ArchOption { get; }
    public static Option<string?> RuntimeOption { get; }
    public static Option<string?> FrameworkOption { get; }
    public static Option<bool> NoBuildOption { get; }
    public static Option<bool> NoRestoreOption { get; }
    public static Option<bool> AotOption { get; }
    public static Option<string[]> PropertyOption { get; }
    public static Option<string?> ProjectOption { get; }

    /// <summary>
    /// Captures zero or more arguments after the <c>--</c> separator and forwards them to the
    /// launched application. System.CommandLine routes all post-<c>--</c> tokens here as
    /// positional arguments; anything typed before <c>--</c> is validated normally.
    /// </summary>
    public static Argument<string[]> PassthroughArgument { get; }

    static RunCommand()
    {
        InputArgument = new Argument<FileSystemInfo>("input")
        {
            Description = "Path to the app to run: a build-output folder, a .cs .NET file-based app, a .csproj or C++ .vcxproj project, a .sln/.slnx solution, a Rust Cargo.toml (experimental), or a directory containing one of those at its top level (default: current directory).",
            Arity = ArgumentArity.ZeroOrOne
        };

        PassthroughArgument = new Argument<string[]>("app-args")
        {
            Description = "Arguments to pass to the launched application. Provide after -- (e.g., winapp run . -- --flag value).",
            Arity = ArgumentArity.ZeroOrMore,
            // Hidden from help/schema: this argument exists only to absorb tokens after '--'
            // so System.CommandLine doesn't reject them. Exposing it would mislead users and
            // schema consumers into thinking `winapp run <input> [<app-args>...]` is
            // a valid direct invocation; in reality, app args MUST be preceded by '--'.
            Hidden = true,
        };

        ManifestOption = new Option<FileInfo>("--manifest")
        {
            HelpName = "path",
            Description = "Path to the Package.appxmanifest (default: auto-detect from input folder or current directory)"
        };

        OutputAppXDirectoryOption = new Option<DirectoryInfo?>("--output-appx-directory")
        {
            HelpName = "dir",
            Description = "Output directory for the loose layout package. If not specified, a directory named AppX inside the input directory will be used."
        };

        ManagedAppXDirectoryOption = new Option<DirectoryInfo?>("--managed-appx-directory")
        {
            Description = "Internal: layout directory winapp created for this deployment and maintains exactly, as it does the generated AppX directory. Used by host-driven Windows Sandbox registration, where the layout must sit beside the deployed payload rather than inside it.",

            // Hidden, like the guest verbs it serves (guest-launch, guest-agent): an internal step of
            // a host-driven workflow, not something to type. It is the same directive the default
            // AppX directory already carries -- "winapp made this, keep it matching the build" --
            // just for a path only the host can name, so the guest is told outright instead of
            // guessing ownership back out of the path it was handed.
            Hidden = true,
        };

        ArgsOption = new Option<string>("--args")
        {
            Description = "Command-line arguments to pass to the application. Alternatively, use -- followed by arguments to avoid escaping (e.g., winapp run . -- --flag value)."
        };

        NoLaunchOption = new Option<bool>("--no-launch")
        {
            Description = "Only create the debug identity and register the package without launching the application"
        };

        WithAliasOption = new Option<bool>("--with-alias")
        {
            Description = "Launch the app using its execution alias instead of AUMID activation. The app runs in the current terminal with inherited stdin/stdout/stderr. Console apps (OutputType=Exe) already do this by default; pass this to force it for a windowed app. winapp adds a uap5:ExecutionAlias to the manifest it stages for you, so no manifest edit is needed."
        };

        WithoutAliasOption = new Option<bool>("--without-alias")
        {
            Description = "Launch via AUMID activation even for a console app, instead of the default execution alias. The app then runs without a console, so it prints nothing to this terminal."
        };

        DebugOutputOption = new Option<bool>("--debug-output")
        {
            Description = "Capture OutputDebugString messages and first-chance exceptions from the launched application, and analyze it if it crashes. winapp attaches as the debugger, so Visual Studio or VS Code can't attach at the same time; use --no-launch to attach your own. Cannot be combined with --no-launch or --json."
        };

        UnregisterOnExitOption = new Option<bool>("--unregister-on-exit")
        {
            Description = "Unregister the development package after the application exits. Only removes packages registered in development mode."
        };

        DetachOption = new Option<bool>("--detach")
        {
            Description = "Launch the application and return immediately without waiting for it to exit. Useful for CI/automation where you need to interact with the app after launch. Local runs print the PID; target runs print the scoped UI target. JSON includes the PID and target scope."
        };

        CleanOption = new Option<bool>("--clean")
        {
            Description = "Remove the existing package's application data (LocalState, settings, etc.) before re-deploying. By default, application data is preserved across re-deployments."
        };

        UniqueIdentityOption = new Option<bool>("--unique-identity")
        {
            Description = "Give this checkout its own package identity and execution aliases, derived from its path, so copies of a packaged app in different worktrees can be registered side by side. Your source manifest is not changed. Not supported for unpackaged, sparse, or bundled apps, or apps that register system-wide extensions such as protocols or file types."
        };

        SymbolsOption = new Option<bool>("--symbols")
        {
            Description = "Download symbols from Microsoft Symbol Server for richer native crash analysis, including the WinUI stowed-exception dispatch stack. Only used with --debug-output. First run downloads symbols and caches them locally; subsequent runs use the cache."
        };

        ExecutableOption = new Option<string?>("--executable")
        {
            HelpName = "path",
            Description = "Path to the executable relative to the input folder. Use to disambiguate when the manifest contains a $targetnametoken$ placeholder and multiple .exe files are present in the input folder."
        };
        ExecutableOption.Aliases.Add("--exe");

        ConfigurationOption = new Option<string>("--configuration")
        {
            HelpName = "name",
            Description = "Project and single-file mode: build configuration (e.g., Debug, Release). Ignored in folder mode. Default: Debug.",
            DefaultValueFactory = _ => "Debug",
        };
        ConfigurationOption.Aliases.Add("-c");

        ArchOption = new Option<string?>("--arch")
        {
            Description = "Project mode: target architecture (x64, arm64, or x86). Ignored in folder mode. Honored for a .cs file-based app too. Default: the current process architecture."
        };

        RuntimeOption = new Option<string?>("--runtime")
        {
            HelpName = "rid",
            Description = "Project mode: target .NET runtime identifier (RID), e.g. win-x64. Only its architecture is used, and it overrides --arch; non-Windows RIDs are rejected. Ignored in folder mode. Honored for a .cs file-based app too."
        };
        RuntimeOption.Aliases.Add("-r");

        FrameworkOption = new Option<string?>("--framework")
        {
            HelpName = "tfm",
            Description = "Project mode: target framework moniker for multi-targeted projects (e.g. net10.0-windows10.0.26100.0). Ignored in folder mode. Rejected for a .cs file-based app, which declares its own with '#:property TargetFramework=...'."
        };
        FrameworkOption.Aliases.Add("-f");

        NoBuildOption = new Option<bool>("--no-build")
        {
            Description = "Project and single-file mode: skip building and run the existing build output (still evaluates output properties). Ignored in folder mode."
        };

        NoRestoreOption = new Option<bool>("--no-restore")
        {
            Description = "Project and single-file mode: skip restoring before build or Native AOT publish. Ignored in folder mode."
        };

        AotOption = new Option<bool>("--aot")
        {
            Description = "Project mode: run the project's configured .NET Native AOT publish. Requires effective PublishAot=true."
        };

        PropertyOption = new Option<string[]>("--property")
        {
            HelpName = "Name=Value",
            Description = "Project and single-file mode: MSBuild property as Name=Value, forwarded to both build and evaluation. Repeatable. Ignored in folder mode.",
            // ZeroOrMore (not OneOrMore) so a valueless '-p' reaches the handler, which emits a
            // --json-aware error; OneOrMore would raise a plain-text parser error, bypassing --json.
            Arity = ArgumentArity.ZeroOrMore,
            AllowMultipleArgumentsPerToken = false,
        };
        PropertyOption.Aliases.Add("-p");

        ProjectOption = new Option<string?>("--project")
        {
            Description = "Project mode: when the input is a solution (.sln/.slnx) or a directory with multiple runnable app projects, selects which project to launch (by name or path). Ignored in folder mode. Rejected for a .cs file-based app, which is itself the project."
        };
    }

    /// <summary>
    /// Turns the two layout-directory options into one value carrying the path and its ownership.
    /// </summary>
    /// <remarks>
    /// The two are mutually exclusive rather than merged: they name the same thing and disagree
    /// about who owns it, and silently preferring one would decide a deletion question by argument
    /// order.
    /// </remarks>
    internal static bool TryResolveLayoutOutput(ParseResult parseResult, out LayoutOutput layoutOutput, out string? error)
    {
        var userSupplied = parseResult.GetValue(OutputAppXDirectoryOption);
        var winappManaged = parseResult.GetValue(ManagedAppXDirectoryOption);

        if (userSupplied is not null && winappManaged is not null)
        {
            layoutOutput = LayoutOutput.Generated;
            error = "--output-appx-directory and --managed-appx-directory cannot be used together. Use --output-appx-directory.";
            return false;
        }

        layoutOutput = (userSupplied, winappManaged) switch
        {
            (not null, _) => LayoutOutput.UserSupplied(userSupplied),
            (_, not null) => LayoutOutput.WinappManaged(winappManaged),
            _ => LayoutOutput.Generated,
        };

        error = null;
        return true;
    }

    public RunCommand() : base("run", "Builds and launches a Windows app (packaged or unpackaged) from a .csproj, .vcxproj, or .sln (via dotnet build or MSBuild), a Rust Cargo.toml (experimental), a .cs file-based app, or a build output folder (default: current directory). Packaged apps launch with package identity. With --aot, runs the project's Native AOT publish instead of a build. A packaged .cs app gets a manifest from its #:property directives; folder input is registered as a debug-signed layout.")
    {
        Arguments.Add(InputArgument);
        Arguments.Add(PassthroughArgument);
        Options.Add(ManifestOption);
        Options.Add(OutputAppXDirectoryOption);
        Options.Add(ManagedAppXDirectoryOption);
        Options.Add(ArgsOption);
        Options.Add(NoLaunchOption);
        Options.Add(WithAliasOption);
        Options.Add(WithoutAliasOption);
        Options.Add(DebugOutputOption);
        Options.Add(DevToolsOption);
        Options.Add(GuestInspectorApplicationOption);
        Options.Add(WatchOption);
        Options.Add(WatchLaunchOption);
        Options.Add(DevToolsSourcesOption);
        Options.Add(UnregisterOnExitOption);
        Options.Add(DetachOption);
        Options.Add(CleanOption);
        Options.Add(UniqueIdentityOption);
        Options.Add(SymbolsOption);
        Options.Add(ExecutableOption);
        Options.Add(ConfigurationOption);
        Options.Add(ArchOption);
        Options.Add(RuntimeOption);
        Options.Add(FrameworkOption);
        Options.Add(NoBuildOption);
        Options.Add(NoRestoreOption);
        Options.Add(AotOption);
        Options.Add(PropertyOption);
        Options.Add(ProjectOption);
        Options.Add(WinAppRootCommand.JsonOption);
        Options.Add(ProfileOption);
        Options.Add(ProfileDurationOption);
        Options.Add(ProfileSizeOption);
        Options.Add(ProfileModeOption);
    }

    public partial class Handler(
        IMsixService msixService,
        IAppLauncherService appLauncherService,
        IPackageRegistrationService packageRegistrationService,
        IDebugOutputService debugOutputService,
        ICurrentDirectoryProvider currentDirectoryProvider,
        IAnsiConsole ansiConsole,
        IStatusService statusService,
        IProjectRunService projectRunService,
        IManifestTemplateService manifestTemplateService,
        IManifestService manifestService,
        IProjectContextDetector projectContextDetector,
        IDevToolsService devToolsService,
        InspectorAliasLauncher inspectorAliasLauncher,
        ExecutionTargetOrchestrator executionTargetOrchestrator,
        GuestApplicationRunner guestApplicationRunner,
        TargetRuntimeService targetRuntimeService,
        IWinappDirectoryService winappDirectoryService,
        ILogger<RunCommand> logger,
        GuestDevToolsHost? guestDevToolsHost = null,
        IPriService? priService = null,
        PerfCaptureService? perfCaptureService = null,
        CargoProjectService? cargoProjectService = null) : AsynchronousCommandLineAction
    {
        private bool _uniqueIdentityRequested;
        private DevelopmentIdentity? _runIdentity;

        // Alias probes are substituted independently of IAppLauncherService in command tests.
        internal Func<string, FileInfo?> ResolveAliasProxy { get; set; } = alias => ExecutionAliasResolver.ResolveAliasPath(alias);

        /// <summary>
        /// Reads which package family owns an alias proxy, or null when that cannot be established.
        /// The proxy is an <c>IO_REPARSE_TAG_APPEXECLINK</c> reparse point, which a
        /// test cannot create, so tests substitute the answer rather than the file.
        /// </summary>
        internal Func<string, string?> ReadAliasOwner { get; set; } =
            path => ExecutionAliasResolver.TryGetAliasPackageFamilyName(path, out var owner) ? owner : null;

        /// <summary>
        /// Telemetry classification for a .NET file-based app, which is known exactly from the input.
        /// </summary>
        /// <remarks>
        /// Fixed rather than detected: a <c>.cs</c> file-based app is by definition a .NET source project,
        /// and probing its directory would let an unrelated <c>.csproj</c> sitting beside it supply the
        /// classification instead. Packaging is left <c>Unknown</c> because it comes from the app's
        /// evaluated <c>WindowsPackageType</c>, which has not been read at this point in the run.
        /// </remarks>
        internal static readonly ProjectContext SingleFileProjectContext = new(
            ProjectFamily.Dotnet,
            ProjectAppFramework.Unknown,
            ProjectTargetKind.SourceProject,
            ProjectContextSource.ResolvedProject,
            ProjectContextConfidence.High,
            ProjectContextPackaging.Unknown,
            ProjectExecutionMode.SingleFile);

        private async Task<int> InvokeCoreAsync(ParseResult parseResult, CancellationToken cancellationToken)
        {
            // GuestLaunchCommand shares this handler (it needs the same app-launcher/package-
            // registration/debug-output dependencies and the extracted post-launch logic) but is a
            // structurally distinct verb with its own option set, so it is dispatched before any of
            // the ordinary run's own parsing runs.
            if (parseResult.CommandResult.Command is GuestLaunchCommand)
            {
                return await InvokeGuestLaunchAsync(parseResult, cancellationToken);
            }
            if (parseResult.GetValue(WatchLaunchOption))
            {
                return await InvokeWatchLaunchAsync(parseResult, cancellationToken);
            }

            _uniqueIdentityRequested = parseResult.GetValue(UniqueIdentityOption);
            _runIdentity = null;

            // input is optional (ArgumentArity.ZeroOrOne). The final FileSystemInfo is resolved
            // below, AFTER the passthrough split, because a bare `winapp run -- <app-arg>` makes the
            // parser greedily bind the first post-'--' token to this positional. That "stolen" case is
            // detected by comparing what the passthrough argument absorbed against the raw post-'--'
            // tokens; when it happens we fall back to the current directory (see resolution below).
            var inputArg = parseResult.GetValue(InputArgument);
            var manifest = parseResult.GetValue(ManifestOption);
            var appArgs = parseResult.GetValue(ArgsOption);
            var noLaunch = parseResult.GetValue(NoLaunchOption);
            var withAlias = parseResult.GetValue(WithAliasOption);
            var withoutAlias = parseResult.GetValue(WithoutAliasOption);
            var debugOutput = parseResult.GetValue(DebugOutputOption);
            var unregisterOnExit = parseResult.GetValue(UnregisterOnExitOption);
            var detach = parseResult.GetValue(DetachOption);
            var clean = parseResult.GetValue(CleanOption);
            var useSymbols = parseResult.GetValue(SymbolsOption);
            var executable = parseResult.GetValue(ExecutableOption);
            var executionTarget = ExecutionTargetSelection.Resolve(parseResult);
            var isJson = parseResult.GetValue(WinAppRootCommand.JsonOption);
            var aot = parseResult.GetValue(AotOption);
            var guestInspectorApplication = parseResult.GetValue(GuestInspectorApplicationOption);
            if (guestInspectorApplication is not null &&
                (!noLaunch || !executionTarget.IsLocal || parseResult.GetValue(DevToolsOption) is DevToolsMode.On or DevToolsMode.Headless ||
                    string.IsNullOrWhiteSpace(guestInspectorApplication)))
            {
                return Fail("Guest inspector alias preparation is only valid during local register-only execution.", isJson);
            }

            if (!TryResolveLayoutOutput(parseResult, out var layoutOutput, out var layoutOutputError))
            {
                return Fail(layoutOutputError!, isJson);
            }

            // Reject a valueless -p/--property. The option uses ZeroOrMore arity so a bare
            // '-p' (no Name=Value) parses without a value instead of raising a System.CommandLine
            // arity error -- which would bypass this command's --json error envelope and print only
            // plain text. Detect it from the raw result: there is one identifier token per '-p'
            // occurrence, so more identifiers than captured value tokens means at least one '-p' was
            // supplied without its argument. Handling it here lets --json callers get structured JSON.
            if (parseResult.GetResult(PropertyOption) is OptionResult propertyResult &&
                propertyResult.IdentifierTokenCount > propertyResult.Tokens.Count)
            {
                return Fail("A --property/-p option was provided without a value. Expected Name=Value (for example: -p WindowsPackageType=None).", isJson);
            }

            // Collect passthrough args from the token stream.
            // With a ZeroOrMore positional argument, System.CommandLine absorbs ALL extra
            // Argument-typed tokens — including unrecognised option-like tokens before '--'.
            // SplitPassthroughTokens uses a count-based diff between the post-'--' token walk
            // and what ZeroOrMore actually absorbed to detect pre-dash invalids without needing
            // to categorise each token by type (which would confuse option values with positionals).
            var allAbsorbed = parseResult.GetValue(PassthroughArgument) ?? [];
            var (passthroughArgs, invalidPreDashTokens) = WindowsCommandLine.SplitPassthroughTokens(
                parseResult.Tokens, allAbsorbed);
            if (invalidPreDashTokens.Count > 0)
            {
                foreach (var bad in invalidPreDashTokens)
                {
                    logger.LogError("{UISymbol} Unrecognized argument: '{Arg}'. To pass arguments to the app, use -- (e.g., winapp run . -- --flag value).", UiSymbols.Error, bad);
                }

                // In --json mode the logger above is suppressed (LogLevel.None), so users would
                // otherwise see only an empty stdout and exit code 1. Emit a structured error so
                // machine-readable callers can surface a useful message.
                if (isJson)
                {
                    var firstBad = invalidPreDashTokens[0];
                    var jsonError = invalidPreDashTokens.Count == 1
                        ? $"Unrecognized argument: '{firstBad}'. To pass arguments to the app, use -- (e.g., winapp run . -- --flag value)."
                        : $"Unrecognized arguments: {string.Join(", ", invalidPreDashTokens.Select(t => $"'{t}'"))}. To pass arguments to the app, use -- (e.g., winapp run . -- --flag value).";
                    PrintJson(aumid: null, processId: null, errorMessage: jsonError);
                }
                return 1;
            }

            // Resolve the effective input path now that the passthrough split is known.
            // ZeroOrOne input + a trailing ZeroOrMore passthrough means the parser binds the
            // FIRST positional token to input even when it appears after '--' (e.g.
            // `winapp run -- --flag`). SplitPassthroughTokens returns the RAW post-'--' tokens
            // (passthroughArgs) independent of that binding, so when input "stole" the first
            // post-'--' token, passthrough absorbed one fewer token than actually followed '--'.
            // In that case (or when no positional was supplied at all) default to the current
            // directory and let ResolveInputAsync decide project-vs-folder mode from cwd (matches
            // `dotnet run`). The stolen token still reaches the app because passthroughArgs is raw.
            var inputStolenFromPassthrough = allAbsorbed.Length < passthroughArgs.Count;
            var inputFsi = (inputArg is null || inputStolenFromPassthrough)
                ? currentDirectoryProvider.GetCurrentDirectoryInfo()
                : inputArg;

            // Preserve the pre-existing "path must exist" guarantee. The input argument no
            // longer uses AcceptExistingOnly (that validator hard-errors on the stolen post-'--'
            // token above, bypassing the --json envelope), so validate a genuinely-provided path
            // here instead. Defaulted/stolen inputs resolve to the current directory and are skipped.
            if (inputArg is not null && !inputStolenFromPassthrough && !inputArg.Exists)
            {
                return Fail($"'{inputArg.FullName}' does not exist.", isJson);
            }

            // Merge '--args' value with any tokens collected after '--'.
            var passthroughStr = WindowsCommandLine.JoinArguments(passthroughArgs);
            if (passthroughStr != null)
            {
                appArgs = string.IsNullOrEmpty(appArgs) ? passthroughStr : $"{appArgs} {passthroughStr}";
            }

            WarnIfNuGetCallerForwardedAWinAppOption(parseResult, passthroughArgs, isJson);

            // Options DevTools can't work with fail only when DevTools was asked for; otherwise they turn the default off.
            var requestedDevTools = parseResult.GetValue(DevToolsOption);
            var explicitDevTools = requestedDevTools is DevToolsMode.On or DevToolsMode.Headless;
            var sandboxDevToolsConflict = !executionTarget.IsLocal && (withAlias || debugOutput || unregisterOnExit);
            if (explicitDevTools && sandboxDevToolsConflict)
            {
                return Fail("Sandbox DevTools uses a retained private launch and does not support --with-alias, --debug-output or --unregister-on-exit. App standard streams are suppressed.", isJson);
            }

            if (explicitDevTools && noLaunch)
            {
                return Fail("--devtools and --no-launch cannot be used together.", isJson);
            }
            if (explicitDevTools && withoutAlias)
            {
                return Fail("--devtools requires a private launch environment and cannot use --without-alias. " +
                    "Launch normally and use 'winapp devtools attach --pid <pid>' for limited late inspection.", isJson);
            }
            if (parseResult.GetValue(WatchOption) &&
                WatchConflict(requestedDevTools is not DevToolsMode.Off, parseResult.GetValue(DetachOption), isJson, debugOutput,
                    parseResult.GetValue(NoBuildOption), parseResult.GetValue(AotOption), executionTarget.IsLocal,
                    clean, unregisterOnExit, parseResult.GetValue(ProfileOption) is not null, noLaunch, withoutAlias) is { } watchConflict)
            {
                return Fail(watchConflict, isJson);
            }
            // A performance trace measures the app, and DevTools' own UI-thread work would show up in it.
            var profiling = parseResult.GetValue(ProfileOption) is not null;
            if (explicitDevTools && profiling)
            {
                return Fail("--profile measures the app without DevTools; remove --devtools or --profile.", isJson);
            }

            // Validate mutually exclusive options. Route through Fail so that under --json these
            // emit the structured error envelope instead of a plain-text banner (Change 2 / L5).
            if (withAlias && noLaunch)
            {
                return Fail("--with-alias and --no-launch cannot be used together.", isJson);
            }

            if (withAlias && withoutAlias)
            {
                return Fail("--with-alias and --without-alias cannot be used together.", isJson);
            }

            if (debugOutput && noLaunch)
            {
                return Fail("--debug-output and --no-launch cannot be used together.", isJson);
            }

            if (isJson && debugOutput)
            {
                return Fail("--json and --debug-output cannot be used together.", isJson);
            }

            if (isJson && withAlias)
            {
                return Fail("--json and --with-alias cannot be used together.", isJson);
            }

            if (unregisterOnExit && noLaunch)
            {
                return Fail("--unregister-on-exit and --no-launch cannot be used together.", isJson);
            }

            if (detach && noLaunch)
            {
                return Fail("--detach and --no-launch cannot be used together.", isJson);
            }

            if (detach && debugOutput)
            {
                return Fail("--detach and --debug-output cannot be used together.", isJson);
            }

            if (detach && withAlias)
            {
                return Fail("--detach and --with-alias cannot be used together.", isJson);
            }

            if (detach && unregisterOnExit)
            {
                return Fail("--detach and --unregister-on-exit cannot be used together.", isJson);
            }

            // --symbols only affects the stowed-exception triage that runs under --debug-output.
            // Warn (non-fatal) when it is supplied on its own so the flag isn't silently ignored.
            if (useSymbols && !debugOutput)
            {
                logger.LogWarning("{UISymbol} --symbols has no effect without --debug-output; ignoring.", UiSymbols.Warning);
            }

            // Validate the input path early so the command fails fast with a clear
            // long-path message before any file system operations are attempted.
            try
            {
                LongPathHelper.ValidatePathLength(inputFsi.FullName);
            }
            catch (InvalidOperationException ex)
            {
                // Route through Fail so this run-local validation emits the structured error
                // envelope under --json instead of a suppressed-logger silent exit (Change 2 / L5).
                // Non-json output is unchanged (Fail's log call is identical to the prior line).
                return Fail(ex.Message, isJson);
            }

            // Probed before the project is resolved or built, so an unsupported host costs seconds
            // rather than a full build — and never silently falls back to running locally.
            if (!executionTarget.IsLocal)
            {
                try
                {
                    await executionTargetOrchestrator.EnsureSupportedAsync(cancellationToken);
                }
                catch (ExecutionTargetException ex)
                {
                    return TargetOutput.Fail(ansiConsole, isJson, ex.Error);
                }
            }

            // Route folder mode (existing, unchanged behavior) vs project mode (build a .csproj).
            // Project mode is keyed on the input pointing at / containing a top-level buildable .csproj.
            RunInputResolution inputResolution;
            try
            {
                var projectSelector = parseResult.GetValue(ProjectOption);
                // Classify candidates (multi-.csproj / solution) under the SAME effective build inputs
                // the subsequent build uses, so a project whose OutputType/test markers are conditional
                // on Configuration/arch/TFM/user -p is picked the way it will build (e.g.
                // `winapp run App.sln -c Release` must not select a Debug-only app then build Release).
                var classificationInputs = BuildClassificationInputs(parseResult);

                // Input resolution runs BEFORE the first `🔎` context line, and for a directory /
                // solution / multi-project input it spawns silent MSBuild classification evaluates that
                // can take a couple of seconds (several on a large solution like AI Dev Gallery) — long
                // enough that the command looks hung with nothing on screen. On a real interactive
                // terminal, animate a spinner around it so liveness shows immediately (~150 ms) instead
                // of a dead gap. Skipped under --verbose (Debug) so any phase traces render plainly, and
                // under --json/--quiet/agent/CI/redirected (ShouldUseLiveSpinner == false), where it runs
                // exactly as before with no status output.
                if (ProgressDisplay.ShouldUseLiveSpinner(ansiConsole, logger) && !logger.IsEnabled(LogLevel.Debug))
                {
                    inputResolution = await ansiConsole.Status()
                        .AutoRefresh(true)
                        .Spinner(Spinner.Known.Dots)
                        .SpinnerStyle(Style.Parse("blue"))
                        .StartAsync("Resolving project...", async _ =>
                            await projectRunService.ResolveInputAsync(inputFsi, cancellationToken, projectSelector, classificationInputs));
                }
                else
                {
                    // No live spinner here (--verbose/--json/--quiet/agent/CI/redirected). Resolution can
                    // still spawn many silent MSBuild classification evaluates for a large solution, so
                    // announce it up front on the plain path — otherwise a redirected/CI run looks hung
                    // with nothing on screen. Suppressed for --json (pure stdout) and --quiet (Info off).
                    if (!isJson && logger.IsEnabled(LogLevel.Information))
                    {
                        logger.LogInformation("{UISymbol} Resolving project...", UiSymbols.Search);
                    }

                    inputResolution = await projectRunService.ResolveInputAsync(inputFsi, cancellationToken, projectSelector, classificationInputs);
                }
                if (inputResolution.Mode == WinAppRunMode.Cargo)
                {
                    if (projectSelector is not null)
                    {
                        return Fail("--project does not apply to Rust projects. Pass the app's folder instead, for example 'winapp run .\\my-app'.", isJson);
                    }
                    inputResolution = inputResolution with
                    {
                        Csproj = await cargoProjectService!.ResolveAppManifestAsync(inputResolution.Csproj!, "run", cancellationToken),
                    };
                }
            }
            catch (ProjectRunException ex)
            {
                return Fail(ex.Message, isJson);
            }

            if (guestInspectorApplication is not null && inputResolution.Mode != WinAppRunMode.Folder)
            {
                return Fail("--guest-inspector-application requires a prebuilt registration layout, not a project or single-file app.", isJson);
            }
            if (explicitDevTools && !executionTarget.IsLocal && inputResolution.Mode != WinAppRunMode.Project)
            {
                return Fail("Sandbox DevTools requires a project with evaluated XAML sources for persistent host comments. Output-only and single-file inputs cannot establish that source owner.", isJson);
            }

            // A run DevTools could not start for (CI, --no-launch, --without-alias, --profile, a Sandbox run, a guest registration)
            // stays plain unless DevTools was asked for, and only a WinUI project gets it by default. 'dotnet run'
            // through the NuGet package hands winapp the build output and the project's framework.
            dotnetRun = string.Equals(parseResult.GetValue(WinAppRootCommand.CallerOption), "nuget-package", StringComparison.Ordinal);
            var winUIProject = inputResolution.Mode == WinAppRunMode.Project
                ? projectContextDetector.DetectProject(inputResolution.Csproj!).Framework == ProjectAppFramework.WinUI
                : inputResolution.Mode == WinAppRunMode.Cargo ? await cargoProjectService!.UsesReactorAsync(inputResolution.Csproj!, cancellationToken)
                : dotnetRun && inputResolution.Mode == WinAppRunMode.Folder &&
                    string.Equals(parseResult.GetValue(WinAppRootCommand.ProjectFrameworkOption), "winui", StringComparison.OrdinalIgnoreCase);
            // A WPF or Windows Forms label doesn't rule out WinUI content hosted in the app, so only the files decide.
            if (explicitDevTools && inputResolution.Mode == WinAppRunMode.Folder && !winUIProject &&
                !WinUIOutputDetector.MayContainWinUI3(inputResolution.ProjectDirectory))
            {
                return Fail($"DevTools requires WinUI 3; '{inputResolution.ProjectDirectory.FullName}' does not contain a WinUI 3 app. " +
                    $"Run with {(dotnetRun ? "-p:WinAppRunDevTools=off" : "--devtools off")} to start the app without DevTools.", isJson);
            }

            devToolsRun = DevToolsResolution.Resolve(requestedDevTools,
                DevToolsResolution.IsCi(ReadCiVariable()),
                noLaunch || withoutAlias || profiling || !executionTarget.IsLocal || guestInspectorApplication is not null,
                winUIProject, requestedDevTools is null ? ReadDefaultMode() : null);
            devToolsReported = requestedDevTools is not null || winUIProject;
            DevToolsRunTelemetryScope.Set(devToolsRun);
            if (parseResult.GetValue(WatchOption) && !devToolsRun.Enabled)
            {
                return Fail(devToolsRun.Source == DevToolsModeSource.NotWinUI
                    ? "--watch relaunches the app with DevTools, which needs a WinUI project."
                    : "--watch relaunches the app with DevTools, which is off for this run. Pass --devtools on or --devtools headless.", isJson);
            }
            AnnounceDefaultDevTools(isJson);
            ProjectContextEvent.Log("run", () =>
                string.Equals(
                    parseResult.GetValue(WinAppRootCommand.CallerOption),
                    "nuget-package",
                    StringComparison.Ordinal)
                    ? projectContextDetector.CreateNuGetContext(
                        parseResult.GetValue(WinAppRootCommand.ProjectFrameworkOption))
                    : inputResolution.Mode switch
                    {
                        // A file-based app is classified from the input itself rather than by probing its
                        // directory. Several .cs files can share a folder with an unrelated .csproj, so a
                        // directory scan would report that project's classification for this app.
                        WinAppRunMode.SingleFile => SingleFileProjectContext,
                        WinAppRunMode.Project => projectContextDetector.DetectProject(inputResolution.Csproj!) with
                        {
                            ExecutionMode = ProjectExecutionMode.Project,
                        },
                        _ => projectContextDetector.DetectDirectory(
                            inputResolution.ProjectDirectory,
                            ProjectTargetKind.BuildOutput) with
                        {
                            Packaging = ProjectContextPackaging.Packaged,
                            ExecutionMode = ProjectExecutionMode.Folder,
                        },
                    });

            if (parseResult.GetValue(WatchOption) &&
                (inputResolution.Mode != WinAppRunMode.Project || ProjectRunService.IsCppProject(inputResolution.Csproj!)))
            {
                return Fail("--watch needs a .NET project (.csproj): 'dotnet watch' rebuilds the project, so it can't run a C++ project, a .cs file or a build output folder.", isJson);
            }

            if (inputResolution.Mode == WinAppRunMode.SingleFile)
            {
                if (aot)
                {
                    return Fail("--aot requires a .csproj or solution; .cs file-based apps are not supported.", isJson);
                }
                return await RunSingleFileModeAsync(parseResult, inputResolution.SingleFile!, layoutOutput, appArgs, isJson, executionTarget, cancellationToken);
            }

            if (inputResolution.Mode == WinAppRunMode.Cargo)
            {
                return aot
                    ? Fail("--aot requires a .csproj or solution. Rust projects always build native code.", isJson)
                    : await RunCargoModeAsync(parseResult, inputResolution.Csproj!, layoutOutput, appArgs, isJson, executionTarget, cancellationToken);
            }

            if (inputResolution.Mode == WinAppRunMode.Project)
            {
                return await RunProjectModeAsync(parseResult, inputResolution.Csproj!, inputResolution.Solution, inputResolution.SelectionReason, appArgs, isJson, executionTarget, cancellationToken);
            }

            if (aot)
            {
                return Fail("--aot requires a .csproj, solution, or source directory that resolves to project mode.", isJson);
            }

            // Folder mode: the FileSystemInfo converter yields a DirectoryInfo for an existing
            // directory. Delegate to the shared pipeline with no project-mode runtime hints, so
            // behavior is identical to before project mode existed.
            var inputFolder = inputResolution.ProjectDirectory;

            // A folder whose only projects are C++ libraries has nothing to run. Say so instead of the generic
            // "manifest not found", but only when folder mode has no manifest to use either.
            if (manifest is null
                && !FindManifest(inputFolder.FullName).Exists
                && !FindManifest(currentDirectoryProvider.GetCurrentDirectory()).Exists
                && ProjectRunService.DescribeCppLibraryOnlyFolder(inputFolder) is { } libraryOnly)
            {
                return Fail(libraryOnly, isJson);
            }

            // Breadcrumb: we reached folder mode because no top-level .csproj/.sln/.slnx with a runnable
            // app was found, so the path is treated as a pre-built layout (nothing is built). Without
            // this, a user troubleshooting why a source directory was not built only sees a later
            // "manifest not found" and can't tell why nothing built. Keep this at debug level: folder
            // mode is the normal, expected path for a build-output directory — including every
            // `dotnet run` through the NuGet package, which always points winapp at the output
            // folder — so at Info it reads as a warning about a situation that is entirely routine.
            if (!isJson && inputFsi is DirectoryInfo && logger.IsEnabled(LogLevel.Debug))
            {
                ansiConsole.MarkupLineInterpolated(
                    $"{UiSymbols.Search} No .csproj/.vcxproj/.sln/.slnx with a runnable app found in '{inputFolder.FullName}' — running it as a build-output folder.");
            }

            // Folder mode has no project to evaluate, so console-ness is read from the built binary's PE
            // subsystem — which is exactly what OutputType compiles to. That keeps the default INFERRED,
            // so an unavailable alias degrades to AUMID instead of failing the run, and it means a plain
            // `winapp run <folder>` on a console app reaches this terminal like every other mode.
            var folderAliasDecision = ResolveAliasLaunch(
                withAlias, withoutAlias, noLaunch, detach, isJson,
                outputType: DetectFolderOutputType(inputFolder, executable));

            var nugetSources = devToolsRun.Enabled ? NuGetDevToolsSources.Read(parseResult.GetValue(DevToolsSourcesOption)) : null;
            return await ExecuteRunPipelineAsync(
                inputFolder, manifest, layoutOutput, appArgs,
                noLaunch, withAlias, debugOutput, unregisterOnExit, detach, clean, useSymbols, executable, isJson,
                runtimeArch: null, projectFile: null, framework: null, noRestore: false, selfContained: false,
                folderAliasDecision, executionTarget, cancellationToken, devTools: devToolsRun.Enabled,
                showOverlay: devToolsRun.ShowToolbar, inspectorApplicationId: guestInspectorApplication,
                devToolsSources: nugetSources?.Sources, devToolsCompilerArtifacts: nugetSources?.Compiler,
                devToolsProject: nugetSources?.Project);
        }

        /// <summary>
        /// Reports the <c>OutputType</c> a build-output folder's executable corresponds to, read from its
        /// PE subsystem. Returns null when no single candidate can be identified, and the caller then
        /// keeps AUMID activation.
        /// </summary>
        /// <remarks>
        /// Only used to choose a launch mechanism, so an ambiguous folder is not worth resolving
        /// precisely: every WinAppSDK self-contained output ships a <c>RestartAgent.exe</c> beside the
        /// app, and guessing wrong here would put an alias on a helper binary.
        /// </remarks>
        private static string? DetectFolderOutputType(DirectoryInfo inputFolder, string? executable)
        {
            try
            {
                if (!inputFolder.Exists)
                {
                    return null;
                }

                FileInfo? candidate = null;
                if (!string.IsNullOrWhiteSpace(executable))
                {
                    // Path.Join, not Combine: --executable is user input, and a rooted value would make
                    // Combine silently discard inputFolder and probe a binary outside the layout.
                    var named = new FileInfo(Path.Join(inputFolder.FullName, executable));
                    candidate = named.Exists ? named : null;
                }
                else
                {
                    // Same deny-list the other executable scans use: a Windows App SDK self-contained
                    // output drops RestartAgent.exe and DeploymentAgent.exe beside the app, and a .NET
                    // self-contained publish adds createdump.exe and apphost.exe. Filtering only one of
                    // them leaves two candidates, and detection would silently give up (issue #790).
                    var executables = inputFolder
                        .EnumerateFiles("*.exe", SearchOption.TopDirectoryOnly)
                        .Where(f => !MsixService.IsRuntimeToolExecutable(f.Name))
                        .Take(2)
                        .ToList();
                    candidate = executables.Count == 1 ? executables[0] : null;
                }

                return candidate is null
                    ? null
                    : PeHelper.IsConsoleSubsystem(candidate.FullName) switch
                    {
                        true => "Exe",
                        false => "WinExe",
                        null => null,
                    };
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                return null;
            }
        }

        /// <summary>
        /// The shared "run a loose layout" pipeline: resolve the manifest, create + register the
        /// debug identity, launch (AUMID or execution alias), and wait/detach as requested. Folder
        /// mode calls this directly; packaged project mode calls it with the build's TargetDir as
        /// <paramref name="inputFolder"/> plus the resolved <paramref name="runtimeArch"/> and
        /// <paramref name="projectFile"/> so the correct-arch Windows App Runtime is installed.
        /// </summary>
        internal async Task<int> ExecuteRunPipelineAsync(
            DirectoryInfo inputFolder,
            FileInfo? manifest,
            LayoutOutput layoutOutput,
            string? appArgs,
            bool noLaunch,
            bool withAlias,
            bool debugOutput,
            bool unregisterOnExit,
            bool detach,
            bool clean,
            bool useSymbols,
            string? executable,
            bool isJson,
            string? runtimeArch,
            FileInfo? projectFile,
            string? framework,
            bool noRestore,
            bool selfContained,
            AliasLaunchDecision aliasDecision,
            ExecutionTargetRef executionTarget,
            CancellationToken cancellationToken,
            Action? onRegistered = null,
            PackageGraphSource? packageGraph = null,
            bool devTools = false,
            bool showOverlay = true,
            IReadOnlyList<string>? devToolsSources = null,
            string? inspectorApplicationId = null,
            FileInfo? appxRecipe = null,
            bool nativeAot = false,
            Services.DevTools.XamlCompilerArtifacts? devToolsCompilerArtifacts = null,
            FileInfo? devToolsProject = null)
        {
            // A non-local target diverges here rather than later: everything below this point registers a
            // package and launches a process on this machine, which is exactly what running
            // somewhere else must not do.
            if (!executionTarget.IsLocal)
            {
                return await ExecutePackagedTargetRunAsync(
                    inputFolder, manifest, layoutOutput, appArgs,
                    noLaunch, aliasDecision, debugOutput, unregisterOnExit, detach, clean, useSymbols, executable, isJson,
                    runtimeArch, projectFile, framework, noRestore, selfContained, packageGraph, appxRecipe, cancellationToken,
                    devTools, showOverlay, devToolsSources, nativeAot, devToolsCompilerArtifacts);
            }

            // The identity is derived from the project or .cs file when there is one, otherwise the folder.
            var developmentIdentity = new DevelopmentIdentityOptions(projectFile?.FullName ?? inputFolder.FullName, _uniqueIdentityRequested);

            uint processId = 0;
            var resolvedUseAlias = aliasDecision.UseAlias;
            string? packageFamilyName = null;
            string? packageFullName = null;
            string? packageName = null;
            string? publisher = null;
            string? applicationId = null;
            string? aumid = null;
            string? errorMessage = null;
            DirectoryInfo? resolvedOutputDir = null;
            InspectorAlias? inspectorAlias = null;
            IReadOnlyDictionary<string, string?>? devToolsEnvironment = null;
            int[] replaced = [];
            int[] closedForDevTools = [];
            string? devToolsStepAside = null;
            var statusMessage = noLaunch ? "Registering packaged application..." : "Launching packaged application...";
            var success = await statusService.ExecuteWithStatusAsync(statusMessage, async (taskContext, cancellationToken) =>
            {
                try
                {
                    // Resolve manifest with priority: --manifest → input folder → cwd
                    FileInfo resolvedManifest;
                    if (manifest != null)
                    {
                        // --manifest no longer uses AcceptExistingOnly (that parser validator hard-errors
                        // before the --json envelope and the packaging-mode gate); validate existence here.
                        if (!manifest.Exists)
                        {
                            throw new FileNotFoundException($"Manifest file not found: {manifest.FullName}");
                        }

                        resolvedManifest = manifest;
                        taskContext.AddDebugMessage($"{UiSymbols.Note} Using specified manifest: {resolvedManifest}");
                    }
                    else
                    {
                        var folderManifest = FindManifest(inputFolder.FullName);
                        if (folderManifest.Exists)
                        {
                            resolvedManifest = folderManifest;
                            taskContext.AddDebugMessage($"{UiSymbols.Note} Using manifest from input folder: {resolvedManifest}");
                        }
                        else
                        {
                            var cwdManifest = FindManifest(currentDirectoryProvider.GetCurrentDirectory());
                            if (cwdManifest.Exists)
                            {
                                resolvedManifest = cwdManifest;
                                taskContext.AddDebugMessage($"{UiSymbols.Note} Using manifest from current directory: {resolvedManifest}");
                            }
                            else
                            {
                                throw new FileNotFoundException(
                                    $"Manifest file not found. Searched in: input folder ({inputFolder.FullName}), current directory ({currentDirectoryProvider.GetCurrentDirectory()}). Use --manifest to specify the path.");
                            }
                        }
                    }

                    // Whether winapp owns this directory decides whether it may later delete files
                    // from it. That travels with the path from the call site (see LayoutOutput):
                    // once the default is filled in, the cases are indistinguishable from the path.
                    var outputAppXDirectory = layoutOutput.Resolve(
                        () => new DirectoryInfo(Path.Combine(inputFolder.FullName, "AppX")));
                    resolvedOutputDir = outputAppXDirectory;

                    // Validate that the manifest and output paths are usable (check long path support if needed)
                    LongPathHelper.ValidatePathLength(resolvedManifest.FullName);
                    LongPathHelper.ValidatePathLength(outputAppXDirectory.FullName);

                    // Held from materialization through registration -- the point at which Windows has
                    // taken its own copy of the layout's contents. A second run against the same
                    // directory could otherwise replace its contents in between, and this run would
                    // register the other one's app. It is released before the run waits on the
                    // application, so an open app never blocks another run against this build output.
                    using var layoutLease = LayoutLease.Acquire(
                        winappDirectoryService.GetGlobalWinappDirectory(),
                        outputAppXDirectory,
                        cancellationToken);

                    // Confirm the alias is free BEFORE registering. Windows silently ignores a claim on an
                    // alias another package owns, so registering first would produce an app whose alias
                    // launches something else — checking here means the run never reaches that state.
                    var effectiveAlias = aliasDecision;
                    string? resolvedAliasName = null;
                    if (effectiveAlias.UseAlias && !devTools)
                    {
                        var probe = AppxManifestDocument.Load(resolvedManifest.FullName);
                        var probeFamily = string.IsNullOrEmpty(probe.IdentityName) || string.IsNullOrEmpty(probe.IdentityPublisher)
                            ? null
                            : appLauncherService.ComputePackageFamilyName(probe.IdentityName, probe.IdentityPublisher);
                        var declaredAliases = probe.GetExecutionAliases();
                        var probeAlias = declaredAliases.Count > 0
                            ? declaredAliases[0]
                            : ExecutionAliasResolver.BuildDefaultAliasName(probeFamily);
                        if (developmentIdentity.UniqueIdentity && probeFamily is not null)
                        {
                            // Check the renamed alias this run will register, not the original one.
                            var derived = DevelopmentIdentityHelper.Create(probe, developmentIdentity.OwnerPath);
                            probeFamily = derived.PackageFamilyName;
                            probeAlias = declaredAliases.Count > 0
                                ? DevelopmentIdentityHelper.RenameAlias(declaredAliases[0], derived.PackageName)
                                : ExecutionAliasResolver.BuildDefaultAliasName(probeFamily);
                        }

                        if (!TryConfirmAliasIsAvailable(effectiveAlias with { AliasName = probeAlias }, probeFamily, isJson))
                        {
                            if (effectiveAlias.Explicit)
                            {
                                return (1, $"{UiSymbols.Error} Execution alias '{probeAlias}' is already owned by another package.");
                            }

                            effectiveAlias = AliasLaunchDecision.Aumid;
                        }
                        else
                        {
                            resolvedAliasName = probeAlias;
                        }
                    }

                    // Step 2: Create and register the debug identity
                    taskContext.AddDebugMessage($"{UiSymbols.Package} Creating debug identity...");
                    // DevTools must start the app itself: a running instance would either keep the old
                    // files locked or receive this launch without DevTools, depending on the app. Without
                    // DevTools the running instance is still closed so its files can be replaced.
                    var runningBefore = ProcessesRunningFromLayout(outputAppXDirectory);
                    if (devTools && runningBefore.Count > 0 && watchIteration is not null)
                    {
                        // Under --watch the previous launch's app is still closing when dotnet watch restarts.
                        runningBefore = await WaitForLayoutToCloseAsync(outputAppXDirectory, cancellationToken);
                    }
                    if (devTools)
                    {
                        try
                        {
                            var sourceProject = projectFile ?? devToolsProject;
                            var sourceManifest = MsixService.ResolveManifestPlaceholders(
                                await File.ReadAllTextAsync(resolvedManifest.FullName, cancellationToken),
                                executable, inputFolder, taskContext);
                            var sourceDocument = AppxManifestDocument.Parse(sourceManifest);
                            var sourceExecutable = sourceDocument.ApplicationExecutable;
                            var managedProject = sourceProject is not null && !ProjectRunService.IsCppProject(sourceProject);
                            var runtimeConfigExists = false;
                            if (!nativeAot && !managedProject && sourceExecutable is { Length: > 0 } && !Path.IsPathRooted(sourceExecutable))
                            {
                                var runtimeConfig = Path.ChangeExtension(sourceExecutable, ".runtimeconfig.json");
                                var usesRecipe = sourceDocument.Document.Root?
                                    .Element(AppxManifestDocument.BuildNs + "Metadata")?
                                    .Elements(AppxManifestDocument.BuildNs + "Item")
                                    .Any(item => string.Equals(item.Attribute("Name")?.Value, "makepri.exe", StringComparison.OrdinalIgnoreCase)) == true;
                                var recipe = appxRecipe ?? (usesRecipe
                                    ? inputFolder.EnumerateFiles("*.build.appxrecipe", SearchOption.TopDirectoryOnly).FirstOrDefault()
                                    : null);
                                runtimeConfigExists = recipe is not null
                                    ? MsixService.RecipeContainsPackageFile(recipe, outputAppXDirectory, runtimeConfig)
                                    : File.Exists(Path.Combine(inputFolder.FullName, runtimeConfig));
                            }
                            var managed = !nativeAot && (managedProject || runtimeConfigExists);
                            devToolsEnvironment = CreateDevToolsEnvironment(sourceProject?.DirectoryName, managed);
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
                        {
                            if (!devToolsRun.FailOpen)
                            {
                                DevToolsRunTelemetryScope.SetOutcome(DevToolsOutcome.Failed);
                                errorMessage = $"Could not prepare DevTools: {RunFailure.Describe(ex)}";
                                return (1, $"{UiSymbols.Error} {errorMessage}");
                            }
                            devToolsStepAside = $"it could not be prepared: {RunFailure.Describe(ex)}";
                            devTools = false;
                            effectiveAlias = AliasLaunchDecision.Aumid;
                        }
                    }
                    if (runningBefore.Count > 0)
                    {
                        var closedAll = runningBefore.All(CloseRunningProcess);
                        // Otherwise every second run of an edit loop would lose DevTools.
                        if (devTools && closedAll)
                        {
                            closedForDevTools = [.. runningBefore];
                            runningBefore = [];
                        }
                        else if (devTools && devToolsRun.FailOpen)
                        {
                            devToolsStepAside = $"the app is already running (PID {string.Join(", ", runningBefore)}) and could not be closed.";
                            devTools = false;
                            effectiveAlias = AliasLaunchDecision.Aumid;
                        }
                    }
                    if (devTools && runningBefore.Count > 0)
                    {
                        errorMessage = $"The app is already running (PID {string.Join(", ", runningBefore)}) and could not be closed. " +
                            "DevTools needs to start it, so close it, then run again.";
                        return (1, $"{UiSymbols.Error} {errorMessage}");
                    }
                    var identityResult = await msixService.AddLooseLayoutIdentityAsync(
                        resolvedManifest,
                        inputFolder,
                        outputAppXDirectory,
                        taskContext,
                        layoutOutput.Reconciliation,
                        clean,
                        executable,
                        runtimeArch,
                        projectFile,
                        framework,
                        noRestore,
                        selfContained,
                        effectiveAlias.UseAlias && !devTools && inspectorApplicationId is null,
                        packageGraph,
                        appxRecipe: appxRecipe,
                        inspectorAlias: devTools || inspectorApplicationId is not null
                            ? new InspectorAliasRequest(inspectorApplicationId, Required: inspectorApplicationId is not null || !devToolsRun.FailOpen)
                            : null,
                        developmentIdentity: developmentIdentity,
                        cancellationToken: cancellationToken);

                    resolvedUseAlias = effectiveAlias.UseAlias;
                    // Re-registering a changed package closes its running instances.
                    replaced = [.. runningBefore.Where(ProcessHasExited)];
                    _runIdentity = identityResult.Identity;
                    if (_runIdentity is { } unique)
                    {
                        taskContext.AddStatusMessage($"{UiSymbols.Info} Unique identity: {unique.PackageFamilyName}");
                        foreach (var (original, renamed) in unique.Aliases)
                        {
                            taskContext.AddStatusMessage($"{UiSymbols.Link} Execution alias: {original} -> {renamed}");
                        }
                    }

                    packageFamilyName = appLauncherService.ComputePackageFamilyName(
                        identityResult.PackageName,
                        identityResult.Publisher);
                    packageFullName = appLauncherService.GetPackageFullName(packageFamilyName);
                    packageName = identityResult.PackageName;
                    publisher = identityResult.Publisher;
                    applicationId = identityResult.ApplicationId;
                    aumid = $"{packageFamilyName}!{applicationId}";

                    taskContext.AddDebugMessage($"{UiSymbols.Package} Package: {identityResult.PackageName}");
                    taskContext.AddDebugMessage($"{UiSymbols.User} Publisher: {publisher}");
                    taskContext.AddDebugMessage($"{UiSymbols.Id} App ID: {applicationId}");
                    taskContext.AddDebugMessage($"{UiSymbols.Link} AUMID: {aumid}");

                    // The package now genuinely exists, so guidance about what it leaves behind is
                    // accurate. Reporting it earlier told users to clean up a registration that a failed
                    // AddLooseLayoutIdentityAsync never created. Launch failures still leave it behind,
                    // which is why this runs before the launch rather than after.
                    onRegistered?.Invoke();

                    if (inspectorApplicationId is not null &&
                        (identityResult.InspectorAlias?.Target is null || identityResult.InspectorAlias.Error is not null))
                    {
                        throw new InvalidOperationException(identityResult.InspectorAlias?.Error ??
                            "Guest registration did not prepare the requested application's inspector alias.");
                    }

                    if (devTools)
                    {
                        inspectorAlias = identityResult.InspectorAlias;
                        return (0, $"{packageFamilyName} registered (AUMID: {aumid})");
                    }

                    if (noLaunch)
                    {
                        return (0, $"{packageFamilyName} registered (AUMID: {aumid})");
                    }

                    if (effectiveAlias.UseAlias)
                    {
                        // Alias launch happens after the status display completes, so its inherited stdio
                        // is not interleaved with the spinner.
                        taskContext.AddDebugMessage($"{UiSymbols.Rocket} Will launch via execution alias...");

                        // Name the alias: when winapp generated it the name carries an opaque publisher
                        // hash, so this is the only way the user learns which command was registered.
                        return resolvedAliasName is { Length: > 0 } registeredAlias
                            ? (0, $"{packageFamilyName} registered (alias: {registeredAlias}, AUMID: {aumid})")
                            : (0, $"{packageFamilyName} registered (AUMID: {aumid})");
                    }

                    // Step 3: Launch the application using IApplicationActivationManager
                    taskContext.AddDebugMessage($"{UiSymbols.Rocket} Launching application...");
                    await PreparePackageProfileAsync(packageFamilyName, cancellationToken);
                    var launchedAfter = DateTime.UtcNow;
                    processId = appLauncherService.LaunchByAumid(aumid, appArgs);
                    await BindProfileAsync(processId, launchedAfter, cancellationToken);

                    return (0, $"{packageFamilyName} launched (PID: {processId})");
                }
                catch (Exception error)
                {
                    errorMessage = RunFailure.Describe(error);
                    return (1, $"{UiSymbols.Error} Failed to launch application: {errorMessage}");
                }
            }, cancellationToken);

            if (success != 0)
            {
                if (isJson)
                {
                    PrintJson(aumid, processId: null, errorMessage);
                }
                return success;
            }

            if (replaced.Length > 0 && !isJson)
            {
                ansiConsole.MarkupLineInterpolated(
                    $"{UiSymbols.Note} Closed the running instance (PID {string.Join(", ", replaced)}) to update its registration.");
            }
            if (closedForDevTools.Length > 0 && !isJson)
            {
                ansiConsole.MarkupLineInterpolated(
                    $"{UiSymbols.Note} Closed {closedForDevTools.Length} running instance(s) of this app (PID {string.Join(", ", closedForDevTools)}) so DevTools starts cold.");
            }
            if (devToolsStepAside is not null)
            {
                DevToolsStepsAside(devToolsStepAside, isJson);
            }

            if (noLaunch)
            {
                if (isJson)
                {
                    PrintJson(aumid, processId: null, errorMessage: null);
                }
                return success;
            }

            if (devTools)
            {
                if (await RunInspectorAliasAsync(inspectorAlias, inputFolder, projectFile ?? devToolsProject, aumid, appArgs,
                    debugOutput, useSymbols, detach, isJson, showOverlay, unregisterOnExit, packageName, packageFullName,
                    devToolsEnvironment!, cancellationToken, devToolsSources, devToolsCompilerArtifacts) is int inspected)
                {
                    return inspected;
                }

                // DevTools stepped aside before launching anything: launch the registered app as a plain run does.
                resolvedUseAlias = false;
                try
                {
                    processId = appLauncherService.LaunchByAumid(aumid!, appArgs);
                }
                catch (Exception error)
                {
                    errorMessage = RunFailure.Describe(error);
                    logger.LogError("{UISymbol} Failed to launch application: {Message}", UiSymbols.Error, errorMessage);
                    if (isJson)
                    {
                        PrintJson(aumid, processId: null, errorMessage);
                    }
                    return 1;
                }
            }

            return await LaunchRegisteredApplicationAsync(
                aumid, packageName, packageFullName, resolvedOutputDir!, inputFolder, appArgs, processId,
                resolvedUseAlias, debugOutput, unregisterOnExit, detach, useSymbols, isJson,
                packageFamilyName, aliasDecision.Explicit, targetSelector: null, cancellationToken);
        }

        /// <summary>
        /// Waits for, detaches from, or drives the debug loop over an application that has already
        /// been launched via AUMID (or is about to launch via alias), then unregisters afterward if
        /// asked.
        /// </summary>
        /// <remarks>
        /// Extracted verbatim from the tail of <see cref="ExecuteRunPipelineAsync"/> (no behavior
        /// change) so the ordinary local run and the guest-launch verb
        /// (<c>InvokeGuestLaunchAsync</c>, in RunCommand.GuestLaunch.cs) -- which never registers or
        /// unregisters anything itself -- share one implementation of "what happens after launch"
        /// rather than risk two that drift apart.
        /// </remarks>
        private async Task<int> LaunchRegisteredApplicationAsync(
            string? aumid,
            string? packageName,
            string? packageFullName,
            DirectoryInfo resolvedOutputDir,
            DirectoryInfo inputFolder,
            string? appArgs,
            uint processId,
            bool withAlias,
            bool debugOutput,
            bool unregisterOnExit,
            bool detach,
            bool useSymbols,
            bool isJson,
            string? packageFamilyName,
            bool aliasWasRequested,
            string? targetSelector,
            CancellationToken cancellationToken)
        {
            if (!isJson && targetSelector is not null && !withAlias && processId > 0)
            {
                WriteTargetLaunchConfirmation(targetSelector, processId, waitForExit: !detach);
            }

            // --detach: return immediately after launch without waiting for exit
            if (detach)
            {
                if (isJson)
                {
                    PrintJson(aumid, processId, errorMessage: null);
                }
                else if (targetSelector is null)
                {
                    // Surface the launched PID for automation, consistent with the unpackaged
                    // project-mode detach path (Change 3 / L6).
                    ansiConsole.WriteLine(processId.ToString());
                }
                return profileRun?.Error is null ? 0 : 1;
            }

            // Alias launch: run in this terminal with inherited stdio. When the alias was a default rather
            // than an explicit request and the app turns out not to have one, fall through to AUMID
            // instead of failing — a default must never turn a run that works into an error.
            if (withAlias)
            {
                var aliasExitCode = await LaunchViaExecutionAliasAsync(
                    resolvedOutputDir, inputFolder, appArgs, debugOutput, useSymbols,
                    packageFullName, packageFamilyName, aliasWasRequested, targetSelector, cancellationToken);
                if (aliasExitCode is int code)
                {
                    if (unregisterOnExit && packageName != null)
                    {
                        await UnregisterDevPackageAsync(packageName, packageFullName);
                    }
                    return code;
                }

                if (aumid != null)
                {
                    try
                    {
                        await PreparePackageProfileAsync(packageFamilyName, cancellationToken);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
                    {
                        return Fail($"Failed to prepare performance capture: {ex.Message}", isJson);
                    }
                    var launchedAfter = DateTime.UtcNow;
                    processId = appLauncherService.LaunchByAumid(aumid, appArgs);
                    await BindProfileAsync(processId, launchedAfter, cancellationToken);
                }
            }

            if (isJson)
            {
                PrintJson(aumid, processId, errorMessage: null);
            }

            // --debug-output: run the debug event loop instead of plain WaitForExit.
            // DebugSetProcessKillOnExit(true) in the debug service handles crash cleanup.
            if (debugOutput)
            {
                var exitCode = await debugOutputService.RunDebugLoopAsync(processId, cancellationToken, useSymbols,
                    symbolSearchPaths: [inputFolder.FullName]);
                if (cancellationToken.IsCancellationRequested)
                {
                    appLauncherService.TerminatePackageProcesses(packageFullName, processId);
                }
                if (unregisterOnExit && packageName != null)
                {
                    await UnregisterDevPackageAsync(packageName, packageFullName);
                }
                return exitCode;
            }

            // Wait for the launched process to exit before returning.
            // The process may have already exited by the time we get here (common for
            // fast-starting apps), in which case GetProcessById throws ArgumentException.
            // PIDs above int.MaxValue cannot be tracked via Process.GetProcessById.
            int appExitCode;
            if (processId > int.MaxValue)
            {
                appExitCode = 0;
            }
            else
            {
                try
                {
                    using var process = Process.GetProcessById(unchecked((int)processId));
                    await process.WaitForExitAsync(cancellationToken);
                    appExitCode = process.ExitCode;
                    HintDebugOutputOnFailure(appExitCode, isJson, cancellationToken);
                }
                catch (ArgumentException)
                {
                    // Process already exited before we could attach — treat as success.
                    appExitCode = 0;
                }
                catch (OperationCanceledException)
                {
                    // Ctrl+C — terminate all processes belonging to the package before exiting.
                    appLauncherService.TerminatePackageProcesses(packageFullName, processId);
                    appExitCode = -1;
                }
            }

            if (unregisterOnExit && packageName != null)
            {
                await UnregisterDevPackageAsync(packageName, packageFullName);
            }

            return appExitCode;
        }

        void PrintJson(string? aumid, uint? processId, string? errorMessage,
            IReadOnlyList<Services.DevTools.XamlSourceExclusion>? sourceWarnings = null, string? sourceError = null,
            GuestDevToolsRunInfo? devTools = null)
        {
            var result = new RunCommandResult
            {
                AUMID = aumid,
                ProcessId = processId,
                Error = errorMessage,
                SourceWarnings = Services.DevTools.XamlSourceExclusion.Collapse(sourceWarnings),
                SourceError = sourceError,
                DevTools = WithDevToolsMode(devTools),
                Profile = profileRun?.Result,
                Identity = _runIdentity,
            };

            var json = JsonSerializer.Serialize(result, RunCommandJsonContext.Output.RunCommandResult);

            // Write the machine-readable payload straight to the underlying stdout writer rather than
            // ansiConsole.WriteLine, which renders through Spectre's word-wrapping layer and injects raw
            // CR/LF *inside* the JSON string values once a message exceeds the (redirected) console width
            // (~80 cols) — corrupting the payload so strict parsers (JsonDocument.Parse) reject it. This
            // mirrors how the other JSON-emitting commands (cert/ui) write their output.
            ansiConsole.Profile.Out.Writer.WriteLine(json);
        }

        /// <summary>
        /// Points the user at <c>--debug-output</c> after an attached app exits with a nonzero code.
        /// Only called from plain (non-debug) waits; skipped for JSON, --quiet, and Ctrl+C.
        /// </summary>
        private void HintDebugOutputOnFailure(int exitCode, bool isJson, CancellationToken cancellationToken)
        {
            if (exitCode == 0 || isJson || cancellationToken.IsCancellationRequested || !logger.IsEnabled(LogLevel.Information))
            {
                return;
            }

            ansiConsole.MarkupLineInterpolated(
                $"{UiSymbols.Note} App exited with code {FormatExitCode(exitCode)}. Rerun with --debug-output for exception details.");
        }

        /// <summary>
        /// Formats an exit code for display: negative codes (typically NTSTATUS/HRESULT values such as
        /// <c>0xC000027B</c>) are shown in hex, others in decimal.
        /// </summary>
        internal static string FormatExitCode(int exitCode)
            => exitCode < 0 ? $"0x{unchecked((uint)exitCode):X8}" : exitCode.ToString(CultureInfo.InvariantCulture);

        private static FileInfo FindManifest(string directory) => ManifestHelper.FindManifest(directory);

        /// <summary>
        /// Unregisters dev-mode packages matching the given name.
        /// Only removes packages where <c>IsDevelopmentMode == true</c>.
        /// </summary>
        /// <summary>
        /// How long exit cleanup may spend removing registrations before giving up.
        /// </summary>
        /// <remarks>
        /// Bounded so a stalled removal cannot hang the shell after the app has already exited.
        /// </remarks>
        private static readonly TimeSpan UnregisterOnExitTimeout = TimeSpan.FromSeconds(30);

        /// <summary>
        /// Removes the development registration this run created, on exit.
        /// </summary>
        /// <remarks>
        /// <para>
        /// Runs on its own bounded token rather than the run's. <c>--unregister-on-exit</c> is a promise
        /// made before the app started, and Ctrl+C — the normal way to stop an inline console app, which
        /// this command now launches through an alias by default — cancels the run's token. Passing that
        /// cancelled token to the removal makes it fail instantly and get swallowed by the catch below,
        /// leaving the registration and its alias behind to interfere with the next run.
        /// </para>
        /// <para>
        /// Only the exact package this run registered is removed. Identity NAME cannot identify it: the
        /// full name carries the publisher hash, so two sideloaded development packages can share
        /// <c>Identity/@Name</c> and still be different packages. Removal passes
        /// <c>preserveAppData: false</c>, so sweeping by name would uninstall another developer's app and
        /// delete its data. When Windows cannot report the full name there is nothing to identify, so this
        /// says so and removes nothing rather than guessing — leaving a registration behind is recoverable,
        /// deleting someone else's data is not.
        /// </para>
        /// </remarks>
        private async Task UnregisterDevPackageAsync(string packageName, string? packageFullName)
        {
            if (string.IsNullOrEmpty(packageFullName))
            {
                logger.LogWarning(
                    "{UISymbol} Could not determine which package '{PackageName}' registered, so it was left registered. Remove it with 'winapp unregister'.",
                    UiSymbols.Warning, packageName);
                return;
            }

            using var cleanupCts = new CancellationTokenSource(UnregisterOnExitTimeout);

            try
            {
                // Windows reports a refused removal as error text rather than an exception, so the return
                // value is the only signal. Logging success regardless would contradict the service's own
                // warning under --verbose and tell the user a registration is gone when it is still there.
                if (await packageRegistrationService.UnregisterByFullNameAsync(packageFullName, preserveAppData: false, cleanupCts.Token))
                {
                    logger.LogDebug("Unregistered package {FullName} on exit.", packageFullName);
                }
                else
                {
                    logger.LogWarning(
                        "{UISymbol} Could not remove '{FullName}' on exit, so it is still registered. Remove it with 'winapp unregister'.",
                        UiSymbols.Warning, packageFullName);
                }
            }
            catch (Exception ex)
            {
                logger.LogDebug("Failed to unregister package on exit: {Message}", ex.Message);
            }
        }

        /// <summary>
        /// Maps a <c>winapp run</c> option to the MSBuild property assignment that configures it
        /// through the NuGet integration. Options absent from this map have no dedicated property and
        /// are pointed at <c>WinAppRunArgs</c> instead.
        /// </summary>
        private static readonly Dictionary<string, string> OptionToMSBuildProperty = new(StringComparer.Ordinal)
        {
            ["--detach"] = "WinAppRunDetach=true",
            ["--no-launch"] = "WinAppRunNoLaunch=true",
            ["--debug-output"] = "WinAppRunDebugOutput=true",
            ["--with-alias"] = "WinAppRunUseExecutionAlias=true",
            ["--without-alias"] = "WinAppRunUseExecutionAlias=false",
            ["--unregister-on-exit"] = "WinAppRunUnregisterOnExit=true",
            ["--clean"] = "WinAppRunClean=true",
            ["--symbols"] = "WinAppRunSymbols=true",
            ["--executable"] = "WinAppRunExecutable=<path>",
            ["--exe"] = "WinAppRunExecutable=<path>",
            ["--args"] = "WinAppLaunchArgs=<args>",
            ["--manifest"] = "WinAppManifestPath=<path>",
            ["--output-appx-directory"] = "WinAppLooseLayoutPath=<path>",
            ["--devtools"] = "WinAppRunDevTools=<on|off|headless>",
        };

        /// <summary>
        /// Migration aid for the <c>dotnet run</c> argument-routing change. The NuGet targets now end
        /// <c>RunArguments</c> with a separator, so everything typed after <c>dotnet run</c> reaches the
        /// application instead of configuring winapp. A project that previously relied on
        /// <c>dotnet run --detach</c> keeps working syntactically but silently changes meaning, and
        /// MSBuild cannot warn about it because it never sees those tokens.
        /// </summary>
        /// <remarks>
        /// Only fires for the NuGet caller: a direct <c>winapp run . -- --detach</c> is an explicit,
        /// unambiguous request to forward the token, so warning there would be noise. Suppressed under
        /// <c>--json</c> to keep stdout a single machine-readable document.
        /// <para>
        /// <see cref="OptionToMSBuildProperty"/> is the whole trigger set. Notices are limited to
        /// options that (a) actually did something on this path before the change and (b) have a
        /// property that replaces them, so every notice carries advice that works. Matching every
        /// option the parser knows would flag ordinary application flags -- <c>--help</c>,
        /// <c>--configuration</c>, <c>-p</c> -- because the project-mode options are ignored in folder
        /// mode, which is the only mode the NuGet targets use. There is deliberately no generic
        /// fallback: it could only guess <c>WinAppRunArgs</c>, and for an option that takes a value
        /// that guess drops the value and produces a command that fails.
        /// </para>
        /// </remarks>
        private void WarnIfNuGetCallerForwardedAWinAppOption(
            ParseResult parseResult,
            IReadOnlyList<string> forwardedArgs,
            bool isJson)
        {
            if (isJson || forwardedArgs.Count == 0 || !logger.IsEnabled(LogLevel.Information))
            {
                return;
            }

            if (!string.Equals(parseResult.GetValue(WinAppRootCommand.CallerOption), "nuget-package", StringComparison.Ordinal))
            {
                return;
            }

            var alreadyReported = new HashSet<string>(StringComparer.Ordinal);
            foreach (var arg in forwardedArgs)
            {
                // An option can arrive attached to its value (--executable=foo.exe, --detach=true).
                // Those spellings configured winapp before this change just as the separated form did,
                // so match on the name and keep the original token in the message.
                var name = arg.Split('=', 2)[0];
                if (!OptionToMSBuildProperty.TryGetValue(name, out var replacement) || !alreadyReported.Add(name))
                {
                    continue;
                }

                // Written through ansiConsole (gated on the logger level) to match how the rest of this
                // command emits user-facing text, so --quiet still suppresses it.
                ansiConsole.MarkupLineInterpolated(
                    $"{UiSymbols.Info} '{arg}' was passed to your application, not to winapp. To configure winapp, use -p:{replacement} instead.");
            }
        }

        /// <summary>
        /// Resolves an alias problem according to how the alias was chosen: an explicit
        /// <c>--with-alias</c> reports <paramref name="reportError"/> and fails the run, while a default
        /// falls back to AUMID activation.
        /// </summary>
        /// <remarks>
        /// The fallback is a WARNING, not a debug line. Reaching it means winapp inferred alias launch,
        /// which it only does for a console app — so falling back to AUMID launches the app into a
        /// process with no console, and it prints nothing. That is the exact silent-success this feature
        /// exists to remove, so the run still succeeds but says why the output is missing.
        /// </remarks>
        private int? FailOrFallBack(bool aliasWasRequested, Action reportError, string reason)
        {
            if (aliasWasRequested)
            {
                reportError();
                return 1;
            }

            logger.LogWarning(
                "{UISymbol} Could not launch via execution alias ({Reason}), so the app was activated by AUMID instead. It will not print to this terminal. Run with --verbose for details.",
                UiSymbols.Warning, reason);
            return null;
        }

        /// <summary>
        /// Launches the app through its execution alias, so it runs in this terminal with inherited
        /// stdin/stdout/stderr. Returns null when the alias cannot be used and the caller should fall
        /// back to AUMID activation.
        /// </summary>
        /// <param name="aliasWasRequested">
        /// Whether the user asked for alias launch by name. An explicit request that cannot be honored is
        /// reported as an error; a default one falls back to AUMID with a warning, because a console app
        /// that prints nothing is a better outcome than a run that refuses to start — as long as the user
        /// is told why the output is missing.
        /// </param>
        private async Task<int?> LaunchViaExecutionAliasAsync(
            DirectoryInfo outputAppXDirectory,
            DirectoryInfo inputFolder,
            string? appArgs,
            bool debugOutput,
            bool useSymbols,
            string? packageFullName,
            string? packageFamilyName,
            bool aliasWasRequested,
            string? targetSelector,
            CancellationToken cancellationToken)
        {
            // Read the manifest that was actually REGISTERED, not whatever the directory probe prefers.
            // Windows registers appxmanifest.xml, but ManifestHelper.FindManifest checks
            // Package.appxmanifest first — so a leftover copy of that name in the layout (for example one
            // the staging cleanup could not delete) would make this read a different manifest than the one
            // whose alias Windows knows about, and report "No execution alias found" for an alias that is
            // in fact registered. Fall back to the probe only when the canonical file is absent.
            var registeredManifest = new FileInfo(Path.Join(outputAppXDirectory.FullName, "appxmanifest.xml"));
            var processedManifest = registeredManifest.Exists
                ? registeredManifest
                : ManifestHelper.FindManifest(outputAppXDirectory.FullName);
            if (!processedManifest.Exists)
            {
                return FailOrFallBack(
                    aliasWasRequested,
                    () => logger.LogError("{UISymbol} Processed manifest not found at {Path}. Cannot determine execution alias.", UiSymbols.Error, processedManifest.FullName),
                    "no processed manifest");
            }

            var content = await File.ReadAllTextAsync(processedManifest.FullName, Encoding.UTF8, cancellationToken);
            var aliases = MsixService.ExtractExecutionAliases(content);

            if (aliases.Count == 0)
            {
                return FailOrFallBack(
                    aliasWasRequested,
                    () => logger.LogError("{UISymbol} No execution alias found in the manifest. Add one with 'winapp manifest add-alias', or launch via AUMID with --without-alias.", UiSymbols.Error),
                    "manifest declares no execution alias");
            }

            // The alias value is attacker-controlled (it comes verbatim from the manifest,
            // which may originate from an untrusted repo). Reject any alias that is not a
            // bare filename before touching the filesystem.
            var alias = aliases[0]; // Use the first alias
            if (!ExecutionAliasResolver.IsSafeAliasName(alias))
            {
                logger.LogError(
                    "{UISymbol} Execution alias '{Alias}' is not a valid bare .exe filename. Aliases must be a single .exe filename with no path separators, drive letters, '..' segments, trailing dots/spaces, or reserved device names (CON, NUL, COM1-9, LPT1-9). Fix the <uap5:ExecutionAlias> entry in the manifest.",
                    UiSymbols.Error,
                    alias);
                return 1;
            }

            // Resolve the alias to the canonical Windows App Execution Alias proxy under
            // %LOCALAPPDATA%\Microsoft\WindowsApps\. Using an absolute path here is the
            // mitigation for the bare-filename CWD/PATH lookup that CreateProcess would
            // otherwise perform — passing just "a.exe" would let an attacker-supplied
            // a.exe in the project folder hijack the launch.
            var aliasFile = ResolveAliasProxy(alias);
            if (aliasFile is null || !aliasFile.Exists)
            {
                return FailOrFallBack(
                    aliasWasRequested,
                    () => logger.LogError(
                        "{UISymbol} Execution alias proxy for '{Alias}' was not found at the expected location ('{ExpectedPath}'). Windows may not have registered the alias yet, or it has been removed. Re-run with --without-alias to launch via AUMID instead.",
                        UiSymbols.Error,
                        alias,
                        aliasFile?.FullName ?? ExecutionAliasResolver.GetDefaultWindowsAppsDirectory()),
                    "alias proxy is missing");
            }

            // An execution alias is a global name, so the proxy that exists may belong to a DIFFERENT
            // package — a second app declaring the same alias does not take it over. Launching it anyway
            // would run someone else's app while reporting that this one was registered, so ownership is
            // verified first, and an unreadable owner is treated as NOT ours: a file at that path which
            // is not a readable app-exec-link is exactly the hijack this guards against.
            if (packageFamilyName != null)
            {
                var aliasOwner = ReadAliasOwner(aliasFile.FullName);
                if (aliasOwner is null)
                {
                    return FailOrFallBack(
                        aliasWasRequested,
                        () => logger.LogError(
                            "{UISymbol} Could not read which package owns the execution alias '{Alias}' at '{Path}'. Refusing to launch it, since it may belong to another app. Re-run with --without-alias to launch via AUMID.",
                            UiSymbols.Error,
                            alias,
                            aliasFile.FullName),
                        "alias owner could not be read");
                }

                if (!string.Equals(aliasOwner, packageFamilyName, StringComparison.OrdinalIgnoreCase))
                {
                    return FailOrFallBack(
                        aliasWasRequested,
                        () => logger.LogError(
                            "{UISymbol} Execution alias '{Alias}' already belongs to package '{Owner}', not '{Expected}'. Windows gives an alias to the first package that claims it, so launching it would run that app instead. Choose a different package name, unregister the owning package, or run with --without-alias to launch via AUMID.",
                            UiSymbols.Error,
                            alias,
                            aliasOwner,
                            packageFamilyName),
                        "alias belongs to another package");
                }
            }

            try
            {
                await PreparePackageProfileAsync(packageFamilyName, cancellationToken);
                var launchedAfter = DateTime.UtcNow;
                using var process = appLauncherService.LaunchExecutable(aliasFile.FullName, appArgs);
                await BindProfileAsync(process.ProcessId, launchedAfter, cancellationToken);

                if (targetSelector is not null)
                {
                    WriteTargetLaunchConfirmation(
                        targetSelector,
                        process.ProcessId,
                        waitForExit: true);
                }

                if (debugOutput)
                {
                    var exitCode = await debugOutputService.RunDebugLoopAsync(process.ProcessId, cancellationToken,
                        useSymbols, symbolSearchPaths: [inputFolder.FullName]);
                    if (cancellationToken.IsCancellationRequested)
                    {
                        appLauncherService.TerminatePackageProcesses(packageFullName, process.ProcessId);
                    }
                    return exitCode;
                }

                try
                {
                    await process.WaitForExitAsync(cancellationToken);
                    HintDebugOutputOnFailure(process.ExitCode, isJson: false, cancellationToken);
                    return process.ExitCode;
                }
                catch (OperationCanceledException)
                {
                    // Ctrl+C — terminate all processes belonging to the package before exiting.
                    appLauncherService.TerminatePackageProcesses(packageFullName, process.ProcessId);
                    return -1;
                }
            }
            catch (Exception ex)
            {
                logger.LogError("{UISymbol} Failed to launch via execution alias '{Alias}' ({Path}): {Error}", UiSymbols.Error, alias, aliasFile.FullName, RunFailure.Describe(ex));
                return 1;
            }
        }

        private void WriteTargetLaunchConfirmation(string targetSelector, uint processId, bool waitForExit)
        {
            ansiConsole.MarkupLineInterpolated(
                $"Started the application in Windows Sandbox (PID: {processId}).");
            ansiConsole.MarkupLineInterpolated(
                $"UI target: --on {targetSelector} -a {processId}");

            if (waitForExit)
            {
                ansiConsole.MarkupLine("Waiting for the application to exit...");
            }
        }
    }
}

internal sealed class RunCommandResult
{
    public string? AUMID { get; set; }
    public uint? ProcessId { get; set; }
    public string? Error { get; set; }
    public RunProfileResult? Profile { get; set; }

    [JsonPropertyName("sourceWarnings")]
    public IReadOnlyList<Services.DevTools.XamlSourceExclusion>? SourceWarnings { get; set; }

    [JsonPropertyName("sourceError")]
    public string? SourceError { get; set; }

    [JsonPropertyName("appSelector")]
    public string? AppSelector { get; set; }

    [JsonPropertyName("devTools")]
    public GuestDevToolsRunInfo? DevTools { get; set; }

    /// <summary>The derived identity, for <c>--unique-identity</c> runs only.</summary>
    public DevelopmentIdentity? Identity { get; set; }

    /// <summary>True when the app ran on an execution target rather than on this machine.</summary>
    /// <remarks>
    /// Every member below is additive and omitted entirely when absent, so a local run's payload is
    /// byte-for-byte what it has always been.
    /// </remarks>
    public bool? Sandbox { get; set; }

    /// <summary>Where <see cref="ProcessId"/> is meaningful, for example <c>sandbox</c>.</summary>
    public string? ProcessScope { get; set; }

    /// <summary>
    /// The exact arguments to append to a <c>winapp ui</c> command to reach this app, for example
    /// <c>--on sandbox -a 4212</c>.
    /// </summary>
    /// <remarks>
    /// Both halves are here on purpose. A process ID means nothing without the target it belongs to,
    /// so this never contains a bare number and never encodes the target into the application value:
    /// a caller that copies this string gets a command that runs where the app actually is, and a
    /// caller that copies only the number gets something that visibly does not work rather than
    /// something that quietly acts on the wrong machine.
    /// </remarks>
    public string? UiTargetArgs { get; set; }

    /// <summary>Which execution target ran it, provider-neutral.</summary>
    public ExecutionTargetInfo? ExecutionTarget { get; set; }
}

/// <summary>Provider-neutral description of the target a command ran on.</summary>
/// <remarks>
/// Explicit target selection populates the same object without changing any existing process,
/// package, or artifact field. The epoch is what scopes the process ID and any window handle: values
/// from a previous generation are rejected rather than resolved against a recreated guest.
/// </remarks>
internal sealed class ExecutionTargetInfo
{
    /// <summary>Target kind, for example <c>sandbox</c>.</summary>
    public string? Kind { get; set; }

    /// <summary>Target identity within that kind, for example <c>default</c>.</summary>
    public string? Id { get; set; }

    /// <summary>Target processor architecture.</summary>
    public string? Architecture { get; set; }

    /// <summary>Opaque generation identity the process ID and handles belong to.</summary>
    public string? Epoch { get; set; }
}

[JsonSerializable(typeof(RunCommandResult))]
[JsonSourceGenerationOptions(
    WriteIndented = true,
    NewLine = "\n",
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
internal partial class RunCommandJsonContext : JsonSerializerContext
{
    private static RunCommandJsonContext? s_output;

    /// <summary>Relaxed escaping, so messages and paths keep their quotes and angle brackets.</summary>
    internal static RunCommandJsonContext Output => s_output ??= new(new JsonSerializerOptions(Default.Options)
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    });
}
