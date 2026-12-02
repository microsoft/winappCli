// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using Microsoft.Extensions.Logging;
using Spectre.Console;
using System.CommandLine;
using System.Runtime.InteropServices;
using System.Text;
using WinApp.Cli.ExecutionTargets.Abstractions;
using WinApp.Cli.Helpers;
using WinApp.Cli.Models;
using WinApp.Cli.Services;
using WinApp.Cli.Services.HotReload;

namespace WinApp.Cli.Commands;

internal partial class RunCommand
{
    public partial class Handler
    {
        /// <summary>
        /// Logs a user-facing error, emits the error-shaped JSON envelope in <c>--json</c> mode, and
        /// returns exit code 1. Consolidates the repeated log + PrintJson + return pattern.
        /// </summary>
        private int Fail(string message, bool isJson)
        {
            logger.LogError("{UISymbol} {Message}", UiSymbols.Error, message);
            if (isJson)
            {
                PrintJson(aumid: null, processId: null, message);
            }
            return 1;
        }

        /// <summary>
        /// Collects the launch/identity options that are only valid for a packaged (MSIX) app and so
        /// must be rejected for an unpackaged one. Shared by the pre-build fast-fail in
        /// <see cref="RunProjectModeAsync"/> and the authoritative post-build gate in
        /// <see cref="RunUnpackagedProjectAsync"/> so both reject the exact same set (issue #676).
        /// </summary>
        private static List<string> CollectUnpackagedIncompatibleOptions(
            bool noLaunch, bool withAlias, bool withoutAlias, bool unregisterOnExit, bool clean, FileInfo? manifest, DirectoryInfo? outputAppXDirectory, string? executable, bool uniqueIdentity)
        {
            var rejected = new List<string>();
            if (noLaunch)
            {
                rejected.Add("--no-launch");
            }
            if (withAlias)
            {
                rejected.Add("--with-alias");
            }
            // An unpackaged app launches its apphost directly and has no manifest to declare an alias in,
            // so opting OUT of one is as meaningless as opting in — silently accepting it would make a
            // packaging mistake look supported.
            if (withoutAlias)
            {
                rejected.Add("--without-alias");
            }
            if (unregisterOnExit)
            {
                rejected.Add("--unregister-on-exit");
            }
            if (clean)
            {
                rejected.Add("--clean");
            }
            if (manifest != null)
            {
                rejected.Add("--manifest");
            }
            if (outputAppXDirectory != null)
            {
                rejected.Add("--output-appx-directory");
            }
            if (!string.IsNullOrWhiteSpace(executable))
            {
                // --executable selects an entry within an MSIX layout; unusable for an unpackaged app.
                rejected.Add("--executable");
            }
            if (uniqueIdentity)
            {
                rejected.Add("--unique-identity");
            }
            return rejected;
        }

        /// <summary>Builds the user-facing message listing the packaged-only options rejected for an unpackaged app.</summary>
        private static string BuildUnpackagedIncompatibleMessage(IReadOnlyList<string> rejected, string csprojName)
            => $"The option(s) {string.Join(", ", rejected)} don't apply to unpackaged apps — they're only valid for packaged (MSIX) apps. " +
               $"'{csprojName}' resolves to an unpackaged WinUI app (WindowsPackageType=None). Remove them, or make the app packaged to use them.";

        /// <summary>
        /// Validates every repeatable <c>-p Name=Value</c> before it becomes an MSBuild argument. Shared by
        /// project and single-file mode so both reject the exact same malformed input with the same message.
        /// </summary>
        /// <param name="errorExitCode">The exit code to return when validation fails; meaningless otherwise.</param>
        /// <returns><see langword="true"/> when every property is well-formed.</returns>
        private bool TryValidateProperties(IReadOnlyList<string> properties, bool isJson, out int errorExitCode)
        {
            if (MsBuildPropertyValidator.Validate(properties) is { } error)
            {
                errorExitCode = Fail(error, isJson);
                return false;
            }

            errorExitCode = 0;
            return true;
        }

        /// <summary>
        /// Project-mode entry point: build the <c>.csproj</c>, resolve its MSBuild
        /// output properties, then launch it as packaged (loose-layout register + AUMID, reusing the
        /// shared folder pipeline) or unpackaged (launch the apphost <c>.exe</c> directly). Folder
        /// mode never reaches here.
        /// </summary>
        private async Task<int> RunProjectModeAsync(
            ParseResult parseResult,
            FileInfo csproj,
            FileInfo? solution,
            string? selectionReason,
            string? appArgs,
            bool isJson,
            ExecutionTargetRef executionTarget,
            CancellationToken cancellationToken)
        {
            // Project-mode build inputs.
            var configuration = parseResult.GetValue(ConfigurationOption) ?? "Debug";
            var archOption = parseResult.GetValue(ArchOption);
            var runtimeOption = parseResult.GetValue(RuntimeOption);
            var noBuild = parseResult.GetValue(NoBuildOption);
            var noRestore = parseResult.GetValue(NoRestoreOption);
            var aot = parseResult.GetValue(AotOption);
            var properties = parseResult.GetValue(PropertyOption) ?? [];

            // Resolve the explicit effective framework ONCE (--framework > bare -p:TargetFramework) so the
            // build and the classification pass (BuildClassificationInputs) share the SAME TFM and never
            // evaluate a different one for a multi-targeted project. The lower-precedence multi-target
            // first-TFM auto-pin still happens in build resolution when this is null.
            var framework = ProjectRunService.ResolveExplicitFramework(parseResult.GetValue(FrameworkOption), properties);

            // Reject malformed -p values early so they never become a nonsensical MSBuild argument.
            if (!TryValidateProperties(properties, isJson, out var propertyError))
            {
                return propertyError;
            }

            // Shared launch/identity options (validity depends on packaging, checked below).
            var noLaunch = parseResult.GetValue(NoLaunchOption);
            var withAlias = parseResult.GetValue(WithAliasOption);
            var withoutAlias = parseResult.GetValue(WithoutAliasOption);
            var debugOutput = parseResult.GetValue(DebugOutputOption);
            var unregisterOnExit = parseResult.GetValue(UnregisterOnExitOption);
            var detach = parseResult.GetValue(DetachOption);
            var clean = parseResult.GetValue(CleanOption);
            var useSymbols = parseResult.GetValue(SymbolsOption);
            var executable = parseResult.GetValue(ExecutableOption);
            var manifest = parseResult.GetValue(ManifestOption);
            var outputAppXDirectory = parseResult.GetValue(OutputAppXDirectoryOption);

            if (!TryResolveLayoutOutput(parseResult, out var layoutOutput, out var layoutOutputError))
            {
                return Fail(layoutOutputError!, isJson);
            }

            // Resolve the target architecture: --runtime's arch beats --arch; else the process arch.
            if (!TryResolveArchitecture(archOption, runtimeOption, out var architecture, out var archError))
            {
                if (aot)
                {
                    return Fail(
                        $"Invalid Native AOT architecture. {archError} Native AOT supports only x64 and arm64.",
                        isJson);
                }
                return Fail(archError!, isJson);
            }

            if (aot && noBuild)
            {
                return Fail("--aot cannot be combined with --no-build. Native AOT must run dotnet publish.", isJson);
            }

            if (aot && architecture is not ("x64" or "arm64"))
            {
                return Fail("--aot supports only x64 and ARM64 Windows targets.", isJson);
            }

            if (aot && manifest is not null)
            {
                return Fail("--manifest cannot be combined with --aot. Configure the project manifest before publishing.", isJson);
            }

            // C++ projects build with Visual Studio's MSBuild, not the .NET SDK, so .NET-only options don't apply.
            var isCpp = ProjectRunService.IsCppProject(csproj);
            if (isCpp && (aot || !string.IsNullOrWhiteSpace(parseResult.GetValue(FrameworkOption))))
            {
                return Fail($"{(aot ? "--aot" : "--framework")} applies to .NET projects and can't be used with a C++ project ({csproj.Name}).", isJson);
            }

            // -p Configuration=Release selects the configuration like -c Release. Both are allowed only when
            // they name the same configuration.
            if (!ProjectRunService.TryResolveConfiguration(
                    configuration, parseResult.GetResult(ConfigurationOption) is { Implicit: false }, properties,
                    out configuration, out var configurationError))
            {
                return Fail(configurationError!, isJson);
            }

            // For C++, -p Platform=ARM64 is how Visual Studio users pick the architecture, so honor it when
            // --arch/--runtime weren't given instead of defaulting to the machine's architecture.
            if (isCpp && archOption is null && runtimeOption is null
                && ProjectRunService.CppArchitectureFromProperties(properties) is { } platformArch)
            {
                architecture = platformArch;
            }

            // Fail before a potentially minutes-long build that could only end in a launch this machine can't
            // perform. --no-launch still builds, and a remote execution target has its own architecture.
            if (!noLaunch && executionTarget.IsLocal && !CanRunArchitecture(architecture, OsArchitecture()))
            {
                var host = OsArchitecture().ToString().ToLowerInvariant();
                // Suggest changing whichever input chose the architecture; --runtime outranks --arch, which outranks -p Platform.
                var buildForHost = runtimeOption is not null ? $"-r win-{host}"
                    : archOption is not null || !isCpp ? $"--arch {host}"
                    : $"-p Platform={ProjectRunService.ToCppPlatform(host)}";
                if (isCpp && (runtimeOption is not null || archOption is not null)
                    && ProjectRunService.CppArchitectureFromProperties(properties) is not null)
                {
                    // A matching -p Platform must change too, or the build rejects the pair as conflicting.
                    buildForHost += $" -p Platform={ProjectRunService.ToCppPlatform(host)}";
                }
                return Fail(
                    $"{csproj.Name} targets {architecture}, which this {host} machine can't run. " +
                    $"Run it on an {architecture} machine, or build for this machine ({buildForHost}).",
                    isJson);
            }

            // Immediate, persistent context line (UX): the pre-build steps below each spawn dotnet and can
            // take several silent seconds. Print WHAT we're about to run — and, when the input was
            // ambiguous, WHY this project was chosen — so the run never looks hung. Suppressed for --json
            // (stdout must stay pure) and --quiet (Information off).
            if (!isJson && logger.IsEnabled(LogLevel.Information))
            {
                var target = aot ? RunArchHelper.ToRuntimeIdentifier(architecture) : architecture;
                var context = new StringBuilder(
                    aot
                        ? $"Native AOT  ·  {csproj.Name}  ·  {configuration} | {target}"
                        : $"{csproj.Name}  ·  {configuration} | {target}");
                if (solution != null)
                {
                    context.Append($"  ·  {solution.Name}");
                }

                if (!string.IsNullOrWhiteSpace(selectionReason))
                {
                    context.Append($" ({selectionReason})");
                }

                ansiConsole.MarkupLineInterpolated($"{UiSymbols.Search} {context}");
            }

            // A capable SDK (≥ 8.0.100) is required for MSBuild --getProperty. C++ projects don't use dotnet;
            // their toolchain is located (with install guidance when missing) by the build itself.
            var workingDir = csproj.Directory ?? new DirectoryInfo(currentDirectoryProvider.GetCurrentDirectory());
            var sdkError = isCpp ? null : await projectRunService.CheckSdkAsync(workingDir, cancellationToken);
            if (sdkError != null)
            {
                return Fail(sdkError, isJson);
            }

            // Build (unless --no-build) and resolve the output properties. ProjectRunService owns the build
            // UX: it streams dotnet's output live and prints the exact invocation; in --json/--quiet mode it
            // routes both to stderr to keep stdout pure.
            var buildOptions = new ProjectRunOptions(configuration, architecture, framework, noBuild, noRestore, properties, isJson, solution,
                CaptureDevToolsSources: devToolsRun.Enabled);

            // Fail fast (issue #676): identity-only options like --no-launch are meaningless for an
            // unpackaged app but are only rejected authoritatively AFTER packaging is known (post-build).
            // Cheaply evaluate WindowsPackageType first and reject now when the project is DEFINITIVELY
            // unpackaged, so the user doesn't pay the full build cost only to be rejected. Skipped under
            // --no-build (no build cost to save), --aot (publishing can change the package type), and C++
            // projects (this probe evaluates with dotnet).
            if (!noBuild && !aot && !isCpp)
            {
                var incompatible = CollectUnpackagedIncompatibleOptions(noLaunch, withAlias, withoutAlias, unregisterOnExit, clean, manifest, outputAppXDirectory, executable, _uniqueIdentityRequested);
                if (incompatible.Count > 0
                    && await projectRunService.IsDefinitivelyUnpackagedAsync(csproj, buildOptions, cancellationToken))
                {
                    return Fail(BuildUnpackagedIncompatibleMessage(incompatible, csproj.Name), isJson);
                }
            }

            // A packaged --watch relaunches the app from a target that runs after ComputeRunArguments, which the .NET 8
            // SDK lacks. Probe the SDK dotnet watch will use (it starts in the current directory); when it's too old,
            // refuse before building if the project already evaluates as packaged, and otherwise after the build.
            var watch = parseResult.GetValue(WatchOption);
            // A WinUI app with XAML pages runs under winapp's own C# hot reload engine (engine B), which needs the build to
            // record the app's compiler arguments. Reactor and other apps without XAML keep dotnet watch, unchanged.
            using var hotReload = watch && devToolsRun.Enabled && !aot && !isCpp && executionTarget.IsLocal && HotReloadCapture.MayHaveXaml(csproj)
                ? HotReloadCapture.Create(csproj) : null;
            if (hotReload is not null)
            {
                buildOptions = buildOptions with { Properties = [.. buildOptions.Properties, .. hotReload.BuildProperties] };
            }
            var packagedWatchSdkError = watch
                ? await projectRunService.CheckPackagedWatchSdkAsync(
                    new DirectoryInfo(currentDirectoryProvider.GetCurrentDirectory()), cancellationToken)
                : null;
            if (packagedWatchSdkError is not null
                && await projectRunService.IsPackagedBeforeBuildAsync(csproj, buildOptions, cancellationToken))
            {
                return Fail(packagedWatchSdkError, isJson);
            }

            ProjectBuildOutcome outcome;
            try
            {
                outcome = aot
                    ? await projectRunService.PublishAotAndResolveAsync(csproj, buildOptions, cancellationToken)
                    : await projectRunService.BuildAndResolveAsync(csproj, buildOptions, cancellationToken);
            }
            catch (ProjectRunException ex)
            {
                return Fail(ex.Message, isJson);
            }

            if (outcome.Resolution is null)
            {
                // Build failed — dotnet already surfaced its diagnostics. Propagate its exit code.
                var code = outcome.ExitCode == 0 ? 1 : outcome.ExitCode;
                if (isJson)
                {
                    var operation = aot ? "Native AOT publish" : "Build";
                    PrintJson(aumid: null, processId: null, $"{operation} failed (exit code {code}).");
                }
                return code;
            }

            var resolution = outcome.Resolution;
            if (devToolsRun is { Enabled: true, FailOpen: false } &&
                resolution.DevToolsUnsupportedFramework is ProjectAppFramework.Wpf or ProjectAppFramework.WinForms)
            {
                var unsupported = resolution.DevToolsUnsupportedFramework == ProjectAppFramework.Wpf ? "WPF" : "Windows Forms";
                return Fail($"DevTools requires WinUI 3; '{csproj.Name}' is a {unsupported}-only project. " +
                    "Run with --devtools off to start the app without DevTools.", isJson);
            }

            if (devToolsRun.Enabled && resolution.DevToolsReactor is { } reactor)
            {
                devToolsReactor = reactor;
                // A watch launch step runs on every restart; the watching run already reported these once.
                foreach (var warning in watchIteration is null ? reactor.Warnings() : [])
                {
                    logger.LogWarning("{Message}", warning);
                }
            }

            if (watch)
            {
                if (hotReload is not null && resolution.DevToolsXamlSources is { Count: > 0 })
                {
                    return await RunHotReloadAsync(csproj, resolution, buildOptions, hotReload, (built, first, token) => built.Packaging == ProjectPackaging.Packaged
                        ? RunPackagedProjectAsync(built, csproj, manifest, layoutOutput, appArgs, noLaunch: false, withAlias, withoutAlias, debugOutput: false,
                            unregisterOnExit, detach: false, clean: clean && first, useSymbols: false, executable, noBuild: false, isJson: false, executionTarget,
                            token, devTools: true, showOverlay: devToolsRun.ShowToolbar)
                        : RunUnpackagedProjectAsync(built, csproj, appArgs, noLaunch: false, withAlias: false, withoutAlias: false, debugOutput: false,
                            unregisterOnExit: false, detach: false, clean: false, useSymbols: false, executable: null, manifest: null, outputAppXDirectory: null,
                            isJson: false, executionTarget, token, devTools: true, showOverlay: devToolsRun.ShowToolbar),
                        cancellationToken);
                }
                if (hotReload is not null && resolution.BuildOptions is { } watchOptions)
                {
                    // dotnet watch builds the way the user's build does, without engine B's capture.
                    resolution = resolution with { BuildOptions = watchOptions with { Properties = [.. watchOptions.Properties.Except(hotReload.BuildProperties)] } };
                }
                if (resolution.Packaging == ProjectPackaging.Packaged && packagedWatchSdkError is not null)
                {
                    return Fail(packagedWatchSdkError, isJson);
                }
                return resolution.Packaging == ProjectPackaging.Packaged
                    ? await RunWatchedPackagedProjectAsync(parseResult, resolution, csproj, solution, buildOptions, appArgs, cancellationToken)
                    : await RunWatchedProjectAsync(resolution, csproj, buildOptions, appArgs,
                        showOverlay: devToolsRun.ShowToolbar, cancellationToken);
            }

            return resolution.Packaging == ProjectPackaging.Packaged
                ? await RunPackagedProjectAsync(
                    resolution, csproj, manifest, layoutOutput, appArgs,
                    noLaunch, withAlias, withoutAlias, debugOutput, unregisterOnExit, detach, clean, useSymbols, executable, noBuild, isJson,
                    executionTarget, cancellationToken, devTools: devToolsRun.Enabled, showOverlay: devToolsRun.ShowToolbar)
                : await RunUnpackagedProjectAsync(
                    resolution, csproj, appArgs,
                    noLaunch, withAlias, withoutAlias, debugOutput, unregisterOnExit, detach, clean, useSymbols, executable, manifest, outputAppXDirectory, isJson,
                    executionTarget, cancellationToken, devTools: devToolsRun.Enabled, showOverlay: devToolsRun.ShowToolbar);
        }

        /// <summary>
        /// Packaged project-mode launch: point the shared folder pipeline at the build's
        /// TargetDir (which contains the MSBuild-generated <c>AppxManifest.xml</c> + recipe) and pass
        /// the resolved arch + project file so the correct-arch Windows App Runtime is installed.
        /// </summary>
        private async Task<int> RunPackagedProjectAsync(
            ProjectRunResolution resolution,
            FileInfo csproj,
            FileInfo? manifest,
            LayoutOutput layoutOutput,
            string? appArgs,
            bool noLaunch,
            bool withAlias,
            bool withoutAlias,
            bool debugOutput,
            bool unregisterOnExit,
            bool detach,
            bool clean,
            bool useSymbols,
            string? executable,
            bool noBuild,
            bool isJson,
            ExecutionTargetRef executionTarget,
            CancellationToken cancellationToken,
            bool devTools = false,
            bool showOverlay = true)
        {
            var targetDir = new DirectoryInfo(resolution.TargetDir);
            if (resolution.IsAot &&
                string.IsNullOrWhiteSpace(resolution.AppxManifestPath))
            {
                return Fail(
                    "The Native AOT publish did not produce a package manifest.",
                    isJson);
            }
            var effectiveManifest = resolution.IsAot
                ? new FileInfo(resolution.AppxManifestPath!)
                : manifest;

            // Guardrail: packaged (per the evaluated WindowsPackageType) but no manifest in the
            // build output is a misconfiguration — surface it clearly instead of the generic
            // "manifest not found" from the shared pipeline (which would also probe the cwd).
            if (effectiveManifest == null && !FindManifest(targetDir.FullName).Exists)
            {
                // Under --no-build the missing manifest most often means --no-build is pointing at a stale
                // or unpackaged build output, not that the project is misconfigured — lead with that.
                var message = noBuild
                    ? $"'{csproj.Name}' resolves to a packaged (MSIX) app but no AppxManifest.xml was found in the build output ({targetDir.FullName}). " +
                      "Remove --no-build to rebuild the packaged layout, or point the run at an up-to-date packaged build."
                    : $"'{csproj.Name}' resolves to a packaged (MSIX) app but no AppxManifest.xml was found in the build output ({targetDir.FullName}). " +
                      "Ensure the project is a packaged WinUI app (EnableMsixTooling=true with a Package.appxmanifest), or force an unpackaged run with -p:WindowsPackageType=None.";
                return Fail(message, isJson);
            }

            // A console project (OutputType=Exe) launches through its execution alias by default so its
            // output reaches this terminal; --without-alias opts back into AUMID activation, and the
            // project's own WinAppRunUseExecutionAlias overrides the default in either direction.
            var aliasDecision = ResolveAliasLaunch(
                withAlias, withoutAlias, noLaunch, detach, isJson,
                resolution.OutputType, resolution.PreferExecutionAlias);

            return await ExecuteRunPipelineAsync(
                targetDir, effectiveManifest, layoutOutput, appArgs,
                noLaunch, withAlias, debugOutput, unregisterOnExit, detach, clean, useSymbols, executable, isJson,
                runtimeArch: resolution.Architecture, projectFile: csproj, framework: resolution.Framework, noRestore: resolution.NoRestore, selfContained: resolution.SelfContained,
                aliasDecision, executionTarget, cancellationToken, packageGraph: ToPackageGraph(resolution.ProjectAssetsFile, resolution.ProjectAssetsRuntimeIdentifier),
                devTools: devTools, showOverlay: showOverlay, devToolsSources: resolution.DevToolsXamlSources, nativeAot: resolution.IsAot,
                appxRecipe: string.IsNullOrWhiteSpace(resolution.AppxRecipePath)
                    ? null
                    : new FileInfo(resolution.AppxRecipePath), devToolsCompilerArtifacts: resolution.DevToolsCompilerArtifacts);
        }

        /// <summary>
        /// Unpackaged project-mode launch: ensure the (framework-dependent) Windows App
        /// Runtime is installed for the app's arch, then launch the apphost <c>.exe</c> directly.
        /// Identity-only options are rejected since there is no MSIX package.
        /// </summary>
        private async Task<int> RunUnpackagedProjectAsync(
            ProjectRunResolution resolution,
            FileInfo csproj,
            string? appArgs,
            bool noLaunch,
            bool withAlias,
            bool withoutAlias,
            bool debugOutput,
            bool unregisterOnExit,
            bool detach,
            bool clean,
            bool useSymbols,
            string? executable,
            FileInfo? manifest,
            DirectoryInfo? outputAppXDirectory,
            bool isJson,
            ExecutionTargetRef executionTarget,
            CancellationToken cancellationToken,
            bool devTools = false,
            bool showOverlay = true)
        {
            // AUTHORITATIVE gate — rejects packaged-only options once packaging is definitively known.
            // RunProjectModeAsync fails fast on the definitively-unpackaged case before building (issue
            // #676); this still catches the indeterminate-then-unpackaged case that only resolves here.
            var rejected = CollectUnpackagedIncompatibleOptions(noLaunch, withAlias, withoutAlias, unregisterOnExit, clean, manifest, outputAppXDirectory, executable, _uniqueIdentityRequested);
            if (rejected.Count > 0)
            {
                return Fail(BuildUnpackagedIncompatibleMessage(rejected, csproj.Name), isJson);
            }

            if (!executionTarget.IsLocal)
            {
                return await ExecuteUnpackagedSandboxRunAsync(
                    resolution, csproj, appArgs, debugOutput, detach, isJson, cancellationToken, devTools, showOverlay);
            }

            var exePath = resolution.RunCommand!; // guaranteed non-null for unpackaged by BuildAndResolveAsync

            // A non-apphost RunCommand (e.g. dotnet) carries its own leading args (exec "<app>.dll") that
            // must precede the user's app args.
            var launchArgs = CombineLaunchArguments(resolution.RunArguments, appArgs);

            // Launch with the caller's current directory (like `dotnet run`), NOT the build-output
            // directory, so apps that resolve config/data files relative to the working directory behave
            // the same. Assembly/resource lookup is unaffected (the apphost resolves those from its own
            // location).
            var workingDirectory = currentDirectoryProvider.GetCurrentDirectory();

            // Install the framework-dependent Windows App Runtime (Framework + DDLM) the app's
            // bootstrapper needs, for the resolved arch. Self-contained apps carry their own copy.
            if (await PrepareUnpackagedRuntimeAsync(resolution, csproj, isJson, cancellationToken) is int runtimeExit)
            {
                return runtimeExit;
            }

            ILaunchedProcess launched;
            Services.DevTools.XamlSourceCoordinates.XamlCoordinateLaunch? coordinates = null;
            IReadOnlyDictionary<string, string?>? environment = null;
            if (devTools)
            {
                try
                {
                    coordinates = await Services.DevTools.XamlSourceCoordinates.XamlCoordinateLaunch.CreateAsync(csproj, resolution.DevToolsXamlSources,
                        resolution.DevToolsCompilerArtifacts, cancellationToken,
                        (snapshot, token) => BindCoordinatePayloadAsync(snapshot, Path.GetDirectoryName(exePath)!, token));
                    var managed = !resolution.IsAot && !ProjectRunService.IsCppProject(csproj);
                    environment = WithHotReloadEnvironment(Services.DevTools.ReactorBuildFacts.ApplyEnvironment(
                        CreateDevToolsEnvironment(csproj.DirectoryName, managed), devToolsReactor), watchAppEnvironment);
                    if (managed &&
                        Services.DevTools.DevToolsStartupHooks.DisabledByRuntimeConfig(Path.ChangeExtension(exePath, ".runtimeconfig.json")))
                    {
                        logger.LogWarning("{Message}", Services.DevTools.DevToolsStartupHooks.DisabledWarning(devToolsReactor is not null));
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    coordinates?.Dispose();
                    coordinates = null;
                    if (!devToolsRun.FailOpen)
                    {
                        return InspectorFailure(null, null, $"Could not prepare DevTools: {RunFailure.Describe(ex)}", isJson);
                    }
                    DevToolsStepsAside($"it could not be prepared: {RunFailure.Describe(ex)}", isJson);
                    devTools = false;
                }
            }
            using var ownedCoordinates = coordinates;
            try
            {
                // For --detach and --json the child must not inherit winapp's standard handles: inheritance
                // would keep the npm wrapper's captured stdout pipe open (blocking a detached launch) and let
                // app output corrupt --json stdout. A foreground, non-JSON run streams inline like `dotnet run`.
                var stdioMode = (detach || isJson) ? LaunchStdioMode.Suppress : LaunchStdioMode.Inherit;
                if (coordinates is not null && environment is not null)
                {
                    environment = coordinates.Apply(environment, Path.GetDirectoryName(exePath)!);
                    if (coordinates.Error is { } coordinateError) { logger.LogWarning("{Message}", coordinateError); }
                    LogSourceExclusions(coordinates.Exclusions);
                }
                await PrepareProfileAsync(new(ExecutableName: Path.GetFileName(exePath)), cancellationToken);

                var launchedAfter = DateTime.UtcNow;
                launched = appLauncherService.LaunchExecutable(exePath, launchArgs, workingDirectory, stdioMode, environment);
                await BindProfileAsync(launched.ProcessId, launchedAfter, cancellationToken);
            }
            catch (Exception ex)
            {
                // A cross-arch apphost (e.g. an arm64 build on an x64 host) fails here with an opaque
                // Win32 "not a valid application" error. If the resolved arch can't run on this machine,
                // enrich the message with actionable guidance instead of surfacing the raw OS error.
                var detail = ex is System.ComponentModel.Win32Exception { NativeErrorCode: ErrorElevationRequired }
                    ? $"{Path.GetFileName(exePath)} requires administrator rights (its manifest sets requireAdministrator). " +
                      "Run winapp from an elevated terminal, or lower the app's UAC execution level for this configuration."
                    : resolution.Architecture is { Length: > 0 } arch && !CanCurrentOsRunArchitecture(arch)
                        ? BuildArchMismatchMessage(arch, RunFailure.Describe(ex))
                        : RunFailure.Describe(ex);
                logger.LogError("{UISymbol} Failed to launch '{Exe}': {Message}", UiSymbols.Error, exePath, detail);
                if (isJson)
                {
                    PrintJson(aumid: null, processId: null, detail);
                }
                return 1;
            }

            // Own the handle for the lifetime of the wait so the exit code survives the process exiting
            // and the PID can't be reused. Disposing doesn't kill the OS process, so --detach can return
            // while the app keeps running.
            using (launched)
            {
                var processId = launched.ProcessId;
                // Under --watch the app must not outlive winapp, even when Ctrl+C ends winapp before it can stop the app.
                using var containment = watchIteration is not null ? ContainProcess(processId) : null;

                if (devTools)
                {
                    return await RunInspectedProcessAsync(launched, null, resolution.TargetDir, debugOutput, useSymbols,
                        detach, isJson, showOverlay, cancellationToken, coordinates);
                }

                // --detach: return immediately, surfacing the PID for automation.
                if (detach)
                {
                    if (isJson)
                    {
                        PrintJson(aumid: null, processId, errorMessage: null);
                    }
                    else
                    {
                        ansiConsole.WriteLine(processId.ToString());
                    }
                    return profileRun?.Error is null ? 0 : 1;
                }

                if (isJson)
                {
                    PrintJson(aumid: null, processId, errorMessage: null);
                }
                else if (logger.IsEnabled(LogLevel.Information))
                {
                    // Confirm the launch so a windowed app (which streams no console output) doesn't look
                    // stuck while winapp waits for it to exit. Mirrors packaged mode's "launched (PID)" line.
                    // Gated on Information so --quiet stays silent.
                    ansiConsole.MarkupLineInterpolated(
                        $"{UiSymbols.Check} Launched {Path.GetFileNameWithoutExtension(csproj.Name)} (PID: {processId})");
                }

                // --debug-output: attach the debug event loop instead of a plain wait.
                if (debugOutput)
                {
                    var debugExit = await debugOutputService.RunDebugLoopAsync(processId, cancellationToken, useSymbols,
                        symbolSearchPaths: [resolution.TargetDir]);
                    if (cancellationToken.IsCancellationRequested)
                    {
                        launched.Kill();
                    }
                    return debugExit;
                }

                var appExitCode = await WaitForLaunchedProcessAsync(launched, cancellationToken);
                HintDebugOutputOnFailure(appExitCode, isJson, cancellationToken);
                return appExitCode;
            }
        }

        /// <summary>
        /// True when the current OS can execute a process of <paramref name="targetArch"/>, accounting for
        /// Windows emulation: an arm64 host runs arm64/x64/x86; an x64 host runs x64/x86 but NOT arm64; an
        /// x86 host runs x86 only. Unknown monikers are treated as runnable so a genuine launch error still
        /// surfaces normally rather than being masked by a false "wrong architecture" message.
        /// </summary>
        internal static bool CanCurrentOsRunArchitecture(string targetArch) =>
            CanRunArchitecture(targetArch, RuntimeInformation.OSArchitecture);

        /// <summary>ERROR_ELEVATION_REQUIRED: the executable's manifest asks for administrator rights.</summary>
        private const int ErrorElevationRequired = 740;

        /// <summary>The OS architecture. A seam so tests can pin the host regardless of the machine running them.</summary>
        internal Func<Architecture> OsArchitecture { get; set; } = () => RuntimeInformation.OSArchitecture;

        internal static bool CanRunArchitecture(string targetArch, Architecture os)
        {
            return targetArch.ToLowerInvariant() switch
            {
                "arm64" => os == Architecture.Arm64,
                "x64" => os is Architecture.X64 or Architecture.Arm64,
                "x86" => os is Architecture.X86 or Architecture.X64 or Architecture.Arm64,
                _ => true,
            };
        }

        /// <summary>
        /// Builds an actionable message for an app built for an architecture this machine can't execute,
        /// replacing the opaque OS "InvalidApplication" error. <paramref name="detail"/> carries the raw
        /// OS error for diagnostics.
        /// </summary>
        private static string BuildArchMismatchMessage(string targetArch, string detail)
        {
            var host = RuntimeInformation.OSArchitecture.ToString().ToLowerInvariant();
            return $"The app was built for {targetArch} but this machine runs {host}, which can't execute {targetArch} binaries. " +
                   $"Rebuild for {host} (for example: --arch {host}) or run the app on an {targetArch} machine. ({detail})";
        }

        /// <summary>
        /// Prepends a non-apphost RunCommand's own launch args (e.g. <c>exec "&lt;app&gt;.dll"</c>) before the
        /// user's app args, so both reach the launcher in the right order. Either side may be null/empty.
        /// </summary>
        internal static string? CombineLaunchArguments(string? runArguments, string? appArgs)
        {
            var parts = new[] { runArguments, appArgs }
                .Where(p => !string.IsNullOrWhiteSpace(p));
            var combined = string.Join(" ", parts);
            return string.IsNullOrWhiteSpace(combined) ? null : combined;
        }

        /// <summary>
        /// Waits for a directly-launched (unpackaged) process to exit and returns its exit code,
        /// mirroring the folder-mode wait semantics (already-exited returns the real code and Ctrl+C
        /// kills the child). The owned handle keeps the exit code valid even if the process exited
        /// before the wait began, so we never misreport a crash as success.
        /// </summary>
        private static async Task<int> WaitForLaunchedProcessAsync(ILaunchedProcess launched, CancellationToken cancellationToken)
        {
            try
            {
                await launched.WaitForExitAsync(cancellationToken);
                return launched.ExitCode;
            }
            catch (OperationCanceledException)
            {
                // Ctrl+C — kill the launched process before exiting.
                launched.Kill();
                return -1;
            }
        }

        /// <summary>
        /// Computes the effective build inputs threaded into candidate classification so a multi-
        /// <c>.csproj</c> directory or solution is resolved under the SAME Configuration/arch/TFM/user
        /// <c>-p</c> the build will use. Returns null when the architecture can't be resolved
        /// (classification then uses defaults and <see cref="RunProjectModeAsync"/> surfaces the arch
        /// error). No-op for folder mode, so evaluating it before mode is known is harmless.
        /// </summary>
        internal static ProjectClassificationInputs? BuildClassificationInputs(ParseResult parseResult)
        {
            var archOption = parseResult.GetValue(ArchOption);
            var runtimeOption = parseResult.GetValue(RuntimeOption);
            if (!TryResolveArchitecture(archOption, runtimeOption, out var architecture, out _))
            {
                return null;
            }

            var properties = parseResult.GetValue(PropertyOption) ?? [];
            // A -c / -p Configuration conflict is reported by RunProjectModeAsync; classify with -c meanwhile.
            _ = ProjectRunService.TryResolveConfiguration(
                parseResult.GetValue(ConfigurationOption) ?? "Debug",
                parseResult.GetResult(ConfigurationOption) is { Implicit: false },
                properties, out var configuration, out _);
            // Share the SAME explicit effective framework the build uses (--framework > bare
            // -p:TargetFramework) so classification and build never evaluate a different TFM.
            var framework = ProjectRunService.ResolveExplicitFramework(parseResult.GetValue(FrameworkOption), properties);
            return new ProjectClassificationInputs(configuration, architecture, framework, properties);
        }

        /// <summary>
        /// Resolves the canonical target architecture from <c>--arch</c> / <c>--runtime</c>.
        /// <c>--runtime</c>'s architecture wins over <c>--arch</c> (mirrors dotnet, where a RID is
        /// more specific); when neither is given, the current process architecture is used.
        /// </summary>
        internal static bool TryResolveArchitecture(string? archOption, string? runtimeOption, out string architecture, out string? error)
            => RunArchHelper.TryResolveArchitecture(archOption, runtimeOption, out architecture, out error);

        /// <summary>
        /// Installs the framework-dependent Windows App Runtime (Framework + DDLM) an unpackaged app's bootstrapper
        /// needs, for the resolved arch. Null when ready (or self-contained); otherwise the exit code to return.
        /// </summary>
        private async Task<int?> PrepareUnpackagedRuntimeAsync(ProjectRunResolution resolution, FileInfo csproj, bool isJson, CancellationToken cancellationToken)
        {
            if (resolution.SelfContained)
            {
                return null;
            }
            string? runtimeErrorMessage = null;
            var runtimeResult = await statusService.ExecuteWithStatusAsync(
                "Preparing Windows App Runtime...",
                async (taskContext, ct) =>
                {
                    try
                    {
                        // Report whether the runtime was actually prepared: a plain console/desktop app
                        // with no Windows App SDK reference is skipped inside, so claiming "ready" would
                        // be a lie. Surface the skip honestly instead.
                        var packageDir = resolution.WindowsAppSdkPackageDir is { } dir ? new DirectoryInfo(dir) : null;
                        var prepared = await msixService.EnsureWindowsAppRuntimeInstalledAsync(csproj, resolution.Architecture, resolution.Framework, resolution.NoRestore, taskContext, ToPackageGraph(resolution.ProjectAssetsFile, resolution.ProjectAssetsRuntimeIdentifier), packageDir, ct);
                        return (0, prepared ? "Windows App Runtime ready" : "No Windows App SDK reference, so the runtime is not needed");
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        // Honor Ctrl+C instead of translating it into a runtime-prep failure message.
                        throw;
                    }
                    catch (Exception ex)
                    {
                        // Capture the actionable detail so --json can surface it too (the status
                        // service consumes the tuple message for the console line only).
                        runtimeErrorMessage = ex.Message;
                        return (1, $"{UiSymbols.Error} Failed to prepare the Windows App Runtime: {ex.Message}");
                    }
                },
                cancellationToken);

            if (cancellationToken.IsCancellationRequested)
            {
                // Ctrl+C during runtime prep: exit as cancelled (matching the launched-process wait)
                // rather than reporting a genuine "Failed to prepare the Windows App Runtime" error.
                return -1;
            }

            if (runtimeResult != 0)
            {
                if (isJson)
                {
                    var jsonError = string.IsNullOrWhiteSpace(runtimeErrorMessage)
                        ? "Failed to prepare the Windows App Runtime."
                        : $"Failed to prepare the Windows App Runtime: {runtimeErrorMessage}";
                    PrintJson(aumid: null, processId: null, jsonError);
                }
                return runtimeResult;
            }
            return null;
        }
    }
}
