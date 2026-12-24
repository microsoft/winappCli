// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using Microsoft.Extensions.Logging;
using Spectre.Console;
using System.CommandLine;
using WinApp.Cli.Helpers;
using WinApp.Cli.Models;
using WinApp.Cli.Services;
using WinApp.Cli.ExecutionTargets.Abstractions;
using WinApp.Cli.ConsoleTasks;

namespace WinApp.Cli.Commands;

internal partial class RunCommand
{
    public partial class Handler
    {
        /// <summary>
        /// Rust project mode: builds with cargo, then runs the app the way its project is set up. With a package manifest
        /// (beside Cargo.toml or from <c>--manifest</c>) it runs packaged; without one it runs the exe directly.
        /// </summary>
        private async Task<int> RunCargoModeAsync(
            ParseResult parseResult,
            FileInfo cargoManifest,
            LayoutOutput layoutOutput,
            string? appArgs,
            bool isJson,
            ExecutionTargetRef executionTarget,
            CancellationToken cancellationToken)
        {
            if (!executionTarget.IsLocal)
            {
                return Fail("--on is not supported for Rust projects yet.", isJson);
            }
            foreach (Option option in new Option[] { FrameworkOption, PropertyOption, RuntimeOption, NoRestoreOption, ExecutableOption })
            {
                if (parseResult.GetResult(option) is { Implicit: false })
                {
                    return Fail($"{option.Name} does not apply to Rust projects.", isJson);
                }
            }
            var configuration = parseResult.GetValue(ConfigurationOption) ?? "Debug";
            if (!CargoProjectService.TryReadConfiguration(configuration, out var release))
            {
                return Fail($"Rust projects build as Debug or Release, not '{configuration}'.", isJson);
            }

            var noLaunch = parseResult.GetValue(NoLaunchOption);
            var withAlias = parseResult.GetValue(WithAliasOption);
            var withoutAlias = parseResult.GetValue(WithoutAliasOption);
            var debugOutput = parseResult.GetValue(DebugOutputOption);
            var unregisterOnExit = parseResult.GetValue(UnregisterOnExitOption);
            var detach = parseResult.GetValue(DetachOption);
            var clean = parseResult.GetValue(CleanOption);
            var useSymbols = parseResult.GetValue(SymbolsOption);
            var manifest = parseResult.GetValue(ManifestOption)
                ?? (FindManifest(cargoManifest.DirectoryName!) is { Exists: true } found ? found : null);
            var packagedOnly = manifest is null
                ? CollectUnpackagedIncompatibleOptions(noLaunch, withAlias, withoutAlias, unregisterOnExit, clean, manifest,
                    parseResult.GetValue(OutputAppXDirectoryOption), executable: null, _uniqueIdentityRequested)
                : [];
            if (packagedOnly.Count > 0)
            {
                return Fail($"{string.Join(", ", packagedOnly)} only works for an app with a package manifest, and '{cargoManifest.DirectoryName}' has none. " +
                    "Add one with 'winapp manifest generate' in that folder, or leave the option out.", isJson);
            }

            CargoProject project;
            FileInfo? executable;
            string architecture;
            try
            {
                project = await cargoProjectService!.ReadAsync(cargoManifest, cancellationToken);
                var quiet = isJson || !logger.IsEnabled(LogLevel.Information);
                if (!quiet)
                {
                    ansiConsole.MarkupLineInterpolated($"{UiSymbols.Search} {project.PackageName}  ·  {configuration}  ·  Rust  ·  {(manifest is null ? "unpackaged" : "packaged")}");
                    ansiConsole.MarkupLineInterpolated($"{UiSymbols.Warning}  {CargoProjectService.ExperimentalNotice}");
                }
                if (manifest is null && !parseResult.GetValue(NoBuildOption))
                {
                    CloseRunningCopies(project, release, quiet);
                }
                executable = await cargoProjectService.BuildAsync(project, release, parseResult.GetValue(NoBuildOption), quiet, cancellationToken,
                    forProfiling: parseResult.GetValue(ProfileOption) is not null);
                if (executable is null)
                {
                    return Fail($"cargo could not build '{project.PackageName}'.", isJson);
                }
                architecture = CargoProjectService.ReadArchitecture(executable, parseResult.GetValue(ArchOption));
            }
            catch (ProjectRunException ex)
            {
                return Fail(ex.Message, isJson);
            }

            StagedCargoApp? staged = null;
            string? prepareError = null;
            var prepared = await statusService.ExecuteWithStatusAsync($"Preparing {project.PackageName}...", async (taskContext, ct) =>
            {
                try
                {
                    if (project.UsesReactor && !CargoProjectService.IsSelfContained(project, executable))
                    {
                        await cargoProjectService.EnsureRuntimeAsync(architecture, taskContext, ct);
                    }
                    if (manifest is not null)
                    {
                        staged = await cargoProjectService.StageAsync(project, executable, "run", manifest, taskContext, ct);
                    }
                    else
                    {
                        CargoProjectService.CopyAssets(project, executable.Directory!);
                    }
                    return (0, $"{project.PackageName} is ready");
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    prepareError = ex.GetBaseException().Message;
                    return (1, $"{UiSymbols.Error} Could not prepare {project.PackageName}: {prepareError}");
                }
            }, cancellationToken);
            if (prepared != 0)
            {
                if (isJson)
                {
                    PrintJson(aumid: null, processId: null, prepareError);
                }
                return prepared;
            }

            if (staged is null)
            {
                // Marked self-contained because the runtime is already in place: nothing here asks .NET for it.
                var resolution = new ProjectRunResolution(cargoManifest, executable.DirectoryName!, executable.FullName,
                    ProjectPackaging.Unpackaged, SelfContained: true, architecture, IsAot: true);
                return await RunUnpackagedProjectAsync(resolution, cargoManifest, appArgs, noLaunch, withAlias, withoutAlias,
                    debugOutput, unregisterOnExit, detach, clean, useSymbols, executable: null, manifest: null,
                    parseResult.GetValue(OutputAppXDirectoryOption), isJson, executionTarget, cancellationToken,
                    devToolsRun.Enabled, devToolsRun.ShowToolbar);
            }

            var aliasDecision = ResolveAliasLaunch(withAlias, withoutAlias, noLaunch, detach, isJson,
                outputType: DetectFolderOutputType(staged.Folder, staged.Executable));
            return await ExecuteRunPipelineAsync(staged.Folder, staged.Manifest, layoutOutput, appArgs, noLaunch, aliasDecision.UseAlias,
                debugOutput, unregisterOnExit, detach, clean, useSymbols, staged.Executable, isJson, runtimeArch: architecture,
                projectFile: null, framework: null, noRestore: false, selfContained: true, aliasDecision, executionTarget,
                cancellationToken, devTools: devToolsRun.Enabled, showOverlay: devToolsRun.ShowToolbar);
        }

        // An unpackaged app runs from cargo's output folder, and cargo can't replace the .exe of a running app.
        private void CloseRunningCopies(CargoProject project, bool release, bool quiet)
        {
            var executable = Path.Join(project.TargetDirectory.FullName, release ? "release" : "debug", project.BinName + ".exe");
            var running = ProcessesRunningFrom(executable);
            foreach (var processId in running)
            {
                if (!CloseRunningProcess(processId))
                {
                    throw new ProjectRunException($"'{project.BinName}' is already running (PID {processId}) and could not be closed, so cargo can't rebuild it. Close it and run again.");
                }
            }
            if (running.Count > 0 && !quiet)
            {
                ansiConsole.MarkupLineInterpolated($"{UiSymbols.Note} Closed the running instance (PID {string.Join(", ", running)}) to rebuild it.");
            }
        }
    }
}