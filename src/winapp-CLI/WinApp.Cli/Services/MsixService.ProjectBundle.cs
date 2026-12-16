// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.IO.Compression;
using WinApp.Cli.ConsoleTasks;
using WinApp.Cli.Helpers;
using WinApp.Cli.Models;

namespace WinApp.Cli.Services;

internal partial class MsixService
{
    /// <summary>
    /// Composes one architecture <c>.msixbundle</c> from packages produced per-slice by project mode (each
    /// already a complete <c>.msix</c>). Validates cross-slice identity/version and distinct architecture,
    /// bundles the produced files via <see cref="IBundleService.CreateBundleAsync"/> (repackaging a slice
    /// only to set its version when <c>--version</c> is given), signs the outer bundle once if requested,
    /// and delivers it transactionally per <c>--output</c> precedence (spec §8).
    /// </summary>
    public async Task<CreateMsixBundleResult> CreateBundleFromPackagesAsync(
        IReadOnlyList<FileInfo> sliceMsixFiles,
        FileInfo? output,
        string? name,
        TaskContext taskContext,
        bool autoSign,
        FileInfo? certPath,
        string certPassword,
        bool generateDevCert,
        bool installDevCert,
        string? publisher,
        string? timestampUrl,
        IfExists certIfExists,
        MsixVersion? version,
        CancellationToken cancellationToken)
    {
        if (sliceMsixFiles.Count < 2)
        {
            throw new InvalidOperationException("A bundle requires at least two package slices.");
        }

        // Extract each slice's manifest for cross-slice validation, naming, and signing-publisher resolution.
        var extractedManifests = new List<FileInfo>();
        var versionDir = new DirectoryInfo(Path.Join(Path.GetTempPath(), $"winapp-bundle-version-{Guid.NewGuid():N}"));
        try
        {
            var slices = new List<(FileInfo Msix, AppxManifestDocument Doc, string Arch)>();
            foreach (var sliceMsix in sliceMsixFiles)
            {
                var msix = sliceMsix;
                var manifestTemp = new FileInfo(Path.Combine(Path.GetTempPath(), $"winapp-bundle-manifest-{Guid.NewGuid():N}.xml"));
                extractedManifests.Add(manifestTemp);
                using (var archive = ZipFile.OpenRead(msix.FullName))
                {
                    // MSIX stores the package manifest at the root as AppxManifest.xml, but zip entry lookup is
                    // case-sensitive and a generic slice can stage it as appxmanifest.xml — match case-insensitively.
                    var entry = archive.GetEntry("AppxManifest.xml")
                        ?? archive.Entries.FirstOrDefault(e => string.Equals(e.FullName, "AppxManifest.xml", StringComparison.OrdinalIgnoreCase))
                        ?? throw new InvalidOperationException($"Bundle slice '{msix.Name}' contains no AppxManifest.xml.");
                    entry.ExtractToFile(manifestTemp.FullName, overwrite: true);
                }
                var doc = AppxManifestDocument.Load(manifestTemp.FullName);
                var arch = doc.IdentityProcessorArchitecture
                    ?? throw new InvalidOperationException($"Bundle slice '{msix.Name}' has no Identity/@ProcessorArchitecture.");

                // --version: a slice the Windows App SDK built still carries the project manifest's version.
                if (version is { } packageVersion && doc.IdentityVersion != packageVersion.ToString())
                {
                    msix = await SetPackageVersionAsync(msix, packageVersion, versionDir.CreateSubdirectory(arch), taskContext, cancellationToken);
                    doc.IdentityVersion = packageVersion.ToString();
                }
                slices.Add((msix, doc, arch));
            }
            sliceMsixFiles = slices.Select(s => s.Msix).ToList();

            // Cross-slice invariants: run the SAME consistency validation the folder-bundle path uses
            // (identity Name/Publisher/Version, capabilities, dependencies, target device families,
            // application IDs, and distinct/non-neutral architectures) rather than a narrower hand-rolled
            // subset, so a project bundle can't ship an inconsistency folder mode would reject.
            var reference = slices[0].Doc;
            var referenceName = reference.IdentityName;
            var referenceVersion = reference.IdentityVersion;

            var validationErrors = bundleValidationService.Validate(
                slices.Select(s => s.Doc).ToList(),
                slices.Select(s => s.Arch).ToList(),
                slices.Select(s => s.Msix.Directory ?? new DirectoryInfo(Path.GetDirectoryName(s.Msix.FullName) ?? ".")).ToList());
            if (validationErrors.Count > 0)
            {
                var details = string.Join(Environment.NewLine, validationErrors.Select(e => $"  - {e.Field}: {e.Message}"));
                throw new InvalidOperationException($"Bundle slices are inconsistent and cannot be composed into one bundle:{Environment.NewLine}{details}");
            }

            if (!MsixVersion.TryParse(referenceVersion, out var bundleVersion))
            {
                throw new InvalidOperationException($"Identity/@Version '{referenceVersion}' is not a canonical four-part MSIX version (e.g. 1.2.3.4).");
            }

            var finalPackageName = ManifestService.CleanPackageName(name ?? referenceName ?? "Package");
            var sortedArches = slices.Select(s => s.Arch).OrderBy(a => a, StringComparer.OrdinalIgnoreCase);
            var defaultBundleFileName = $"{finalPackageName}_{referenceVersion}_{string.Join("_", sortedArches)}.msixbundle";

            // Output precedence: an explicit --output .msixbundle file, else an --output directory, else cwd.
            FileInfo finalBundlePath;
            if (output != null && Path.HasExtension(output.Name)
                && string.Equals(Path.GetExtension(output.Name), ".msixbundle", StringComparison.OrdinalIgnoreCase))
            {
                finalBundlePath = output;
            }
            else
            {
                var destinationDir = output?.FullName ?? currentDirectoryProvider.GetCurrentDirectoryInfo().FullName;
                finalBundlePath = new FileInfo(Path.Combine(destinationDir, defaultBundleFileName));
            }
            if (!finalBundlePath.Directory!.Exists)
            {
                finalBundlePath.Directory.Create();
            }

            // Stage → sign → atomic replace: bundle to a sibling temp path, sign it, then move over the
            // destination only after success so an existing artifact is never clobbered on failure.
            var stagingBundle = CreateStagingSiblingPath(finalBundlePath);
            try
            {
                await bundleService.CreateBundleAsync(sliceMsixFiles, stagingBundle, taskContext, bundleVersion, cancellationToken);

                var signed = false;
                if (autoSign)
                {
                    await SignMsixPackageAsync(
                        finalBundlePath.Directory!, certPassword, generateDevCert, installDevCert,
                        finalPackageName, publisher ?? reference.IdentityPublisher,
                        stagingBundle, certPath, extractedManifests[0], taskContext, cancellationToken, timestampUrl, certIfExists);
                    signed = true;
                }

                File.Move(stagingBundle.FullName, finalBundlePath.FullName, overwrite: true);
                var sliceResults = slices
                    .Select(s => new BundleSliceInfo(s.Msix.Directory!, s.Arch, s.Msix))
                    .ToList();
                return new CreateMsixBundleResult(finalBundlePath, signed, sliceResults);
            }
            catch
            {
                try
                {
                    stagingBundle.Refresh();
                    if (stagingBundle.Exists)
                    {
                        stagingBundle.Delete();
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                {
                    // Best-effort cleanup of the staged bundle.
                }
                throw;
            }
        }
        finally
        {
            TryDeleteDirectory(versionDir);
            foreach (var manifest in extractedManifests)
            {
                try
                {
                    manifest.Refresh();
                    if (manifest.Exists)
                    {
                        manifest.Delete();
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                {
                    // Best-effort cleanup of extracted temp manifests.
                }
            }
        }
    }
}
