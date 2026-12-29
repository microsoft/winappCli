// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using Microsoft.Extensions.Logging;
using Spectre.Console;
using System.CommandLine;
using WinApp.Cli.Helpers;
using WinApp.Cli.Services;

namespace WinApp.Cli.Commands;

internal partial class PackageCommand
{
    public partial class Handler
    {
        /// <summary>
        /// Rust project mode: builds with cargo, then packages only the files the app needs at run time. A project with no
        /// package manifest gets one generated in cargo's output folder.
        /// </summary>
        private async Task<int> RunCargoProjectModeAsync(ParseResult parseResult, FileInfo cargoManifest, CancellationToken cancellationToken)
        {
            foreach (Option option in new Option[] { FrameworkOption, PropertyOption, NoRestoreOption, ExecutableOption, SelfContainedOption })
            {
                if (parseResult.GetResult(option) is { Implicit: false })
                {
                    return Fail(option == SelfContainedOption
                        ? "--self-contained does not apply to Rust projects. Call windows_reactor_setup::as_self_contained() in build.rs instead."
                        : $"{option.Name} does not apply to Rust projects.");
                }
            }
            var configuration = parseResult.GetValue(ConfigurationOption) ?? "Release";
            if (!CargoProjectService.TryReadConfiguration(configuration, out var release))
            {
                return Fail($"Rust projects build as Debug or Release, not '{configuration}'.");
            }
            var architectures = parseResult.GetValue(ArchOption) ?? [];
            if (architectures.Length > 1)
            {
                return Fail("Multi-architecture bundles aren't supported for Rust projects yet.");
            }
            var output = parseResult.GetValue(OutputOption);
            if (ValidateOutputExtension(output, isBundle: false) is { } outputExtensionError)
            {
                logger.LogError("{Message}", outputExtensionError);
                return 1;
            }
            var certPath = parseResult.GetValue(CertOption);
            var generateCert = parseResult.GetValue(GenerateCertOption);
            var noSign = parseResult.GetValue(NoSignOption);
            if (noSign && (certPath != null || generateCert))
            {
                return Fail("--no-sign cannot be combined with --cert or --generate-cert.");
            }

            CargoProject project;
            FileInfo? executable;
            string architecture;
            try
            {
                cargoManifest = await cargoProjectService!.ResolveAppManifestAsync(cargoManifest, "package", cancellationToken);
                project = await cargoProjectService.ReadAsync(cargoManifest, cancellationToken);
                var quiet = !logger.IsEnabled(LogLevel.Information);
                if (!quiet)
                {
                    ansiConsole.MarkupLineInterpolated($"{UiSymbols.Search} {project.PackageName}  ·  {configuration}  ·  Rust");
                    ansiConsole.MarkupLineInterpolated($"{UiSymbols.Warning}  {CargoProjectService.ExperimentalNotice}");
                }
                executable = await cargoProjectService.BuildAsync(project, release, parseResult.GetValue(NoBuildOption), quiet, cancellationToken);
                if (executable is null)
                {
                    return Fail($"cargo could not build '{project.PackageName}'.");
                }
                architecture = CargoProjectService.ReadArchitecture(executable, architectures.FirstOrDefault());
            }
            catch (ProjectRunException ex)
            {
                return Fail(ex.Message);
            }

            var manifest = parseResult.GetValue(ManifestOption)
                ?? (ManifestHelper.FindManifest(cargoManifest.DirectoryName!) is { Exists: true } found ? found : null);
            return await statusService.ExecuteWithStatusAsync("Creating MSIX package...", async (taskContext, ct) =>
            {
                try
                {
                    var staged = await cargoProjectService.StageAsync(project, executable, "package", manifest, taskContext, ct);
                    if (staged.GeneratedManifest)
                    {
                        taskContext.AddStatusMessage($"{UiSymbols.Info} No package manifest in the project, so one was generated for this package. Changes to it are lost next time; run 'winapp manifest generate' in the project for one you can edit.");
                    }
                    var (vcRuntime, missingVcRuntime) = await cargoProjectService.AddVcRuntimeAsync(staged.Folder, architecture, ct);
                    taskContext.AddStatusMessage($"{UiSymbols.Info} Included: {string.Join(", ", staged.Included.Concat(vcRuntime))}");
                    if (staged.LeftOut.Count > 0)
                    {
                        taskContext.AddStatusMessage($"{UiSymbols.Note} Left out: {string.Join(", ", staged.LeftOut)}. Other apps build into the same folder, so these may be theirs. If this app needs them, put them in an Assets folder beside its Cargo.toml.");
                    }
                    if (missingVcRuntime.Count > 0)
                    {
                        taskContext.AddStatusMessage($"{UiSymbols.Warning} {string.Join(", ", missingVcRuntime)} was not found in Visual Studio, so the app won't start on a PC without the Visual C++ Redistributable. " +
                            "To build it into the app instead, set RUSTFLAGS to -Ctarget-feature=+crt-static and package again.");
                    }
                    if (CargoProjectService.HoldsSourcePath(project, executable))
                    {
                        taskContext.AddStatusMessage($"{UiSymbols.Warning} The app has its source folder's path built in, usually from env!(\"CARGO_MANIFEST_DIR\"). Files it loads from there are missing on other PCs. " +
                            "Put them in an Assets folder beside Cargo.toml and find them with std::env::current_exe() instead.");
                    }
                    else if (CargoProjectService.FindAssets(project) is null)
                    {
                        taskContext.AddStatusMessage($"{UiSymbols.Info} To include images or data files, put them in an Assets folder beside Cargo.toml. They are copied beside the exe.");
                    }

                    // The staged manifest already names the runtime the app needs, or the app carries its own.
                    var result = await msixService.CreateMsixPackageAsync(
                        staged.Folder, output, taskContext, parseResult.GetValue(NameOption), parseResult.GetValue(SkipPriOption),
                        !noSign && (certPath != null || generateCert), certPath, parseResult.GetRequiredValue(CertPasswordOption),
                        generateCert, parseResult.GetValue(InstallCertOption), parseResult.GetValue(PublisherOption), staged.Manifest,
                        true, staged.Executable,
                        projectFile: null,
                        noRestore: true,
                        targetArch: architecture,
                        runtimeAlreadyBundled: true,
                        certIfExists: parseResult.GetValue(IfExistsOption),
                        version: GetPackageVersion(parseResult),
                        cancellationToken: ct);

                    taskContext.AddStatusMessage($"{UiSymbols.Package} Package: {result.MsixPath}");
                    if (result.Signed)
                    {
                        taskContext.AddStatusMessage($"{UiSymbols.Lock} Package has been signed");
                    }
                    return (0, "MSIX package creation completed.");
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    taskContext.AddDebugMessage($"Stack Trace: {ex.StackTrace}");
                    return (1, $"{UiSymbols.Error} Failed to create MSIX package: {ex.GetBaseException().Message}");
                }
            }, cancellationToken);
        }
    }
}