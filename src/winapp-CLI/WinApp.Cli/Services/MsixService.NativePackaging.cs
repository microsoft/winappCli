// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.IO.Compression;
using WinApp.Cli.ConsoleTasks;
using WinApp.Cli.Helpers;
using WinApp.Cli.Models;
using WinApp.Cli.Tools;

namespace WinApp.Cli.Services;

internal partial class MsixService
{
    /// <summary>
    /// Delivers a package the Windows App SDK MSIX targets already produced (see
    /// <c>ProjectRunService.PublishNativeMsixAsync</c>): copies it to the final destination per the same
    /// precedence as folder packaging (<c>--output</c> file/dir, else the current directory) and signs it
    /// once if requested. The payload (including the Native AOT native binary) is exactly what the SDK
    /// produced; with <c>--version</c>, only the package manifest's Identity/@Version changes.
    /// </summary>
    public async Task<CreateMsixPackageResult> DeliverNativeMsixAsync(
        FileInfo producedMsix,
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
        if (version is null)
        {
            return await DeliverNativeMsixCoreAsync(producedMsix, output, name, taskContext, autoSign, certPath, certPassword,
                generateDevCert, installDevCert, publisher, timestampUrl, certIfExists, cancellationToken);
        }

        var versionDir = new DirectoryInfo(Path.Join(Path.GetTempPath(), $"winapp-native-version-{Guid.NewGuid():N}"));
        versionDir.Create();
        try
        {
            var versioned = await SetPackageVersionAsync(producedMsix, version.Value, versionDir, taskContext, cancellationToken);
            return await DeliverNativeMsixCoreAsync(versioned, output, name, taskContext, autoSign, certPath, certPassword,
                generateDevCert, installDevCert, publisher, timestampUrl, certIfExists, cancellationToken);
        }
        finally
        {
            TryDeleteDirectory(versionDir);
        }
    }

    /// <summary>
    /// Writes a copy of an unsigned, already-built package into <paramref name="destinationDir"/> with
    /// Identity/@Version set to <paramref name="version"/>. The package is unpacked, only its manifest
    /// changes, and the same files are packed again. The copy keeps the original file name, with the old
    /// version in it replaced by the new one (e.g. App_1.0.0.0_x64.msix becomes App_1.2.3.4_x64.msix).
    /// </summary>
    internal async Task<FileInfo> SetPackageVersionAsync(
        FileInfo package,
        MsixVersion version,
        DirectoryInfo destinationDir,
        TaskContext taskContext,
        CancellationToken cancellationToken)
    {
        var unpackDir = new DirectoryInfo(Path.Join(Path.GetTempPath(), $"winapp-unpack-{Guid.NewGuid():N}"));
        try
        {
            var packagePath = LongPathHelper.EnsureExtendedLengthPrefix(package.FullName);
            var unpackPath = LongPathHelper.EnsureExtendedLengthPrefix(unpackDir.FullName);
            await buildToolsService.RunBuildToolAsync(new MakeAppxTool(), $@"unpack /o /nv /p ""{packagePath}"" /d ""{unpackPath}""", taskContext, cancellationToken: cancellationToken);

            // makeappx pack writes these itself and warns about (or rejects) copies in the input folder.
            foreach (var footprint in new[] { "AppxBlockMap.xml", "AppxSignature.p7x", "[Content_Types].xml" })
            {
                File.Delete(Path.Join(unpackDir.FullName, footprint));
            }

            var manifestPath = Path.Join(unpackDir.FullName, "AppxManifest.xml");
            if (!File.Exists(manifestPath))
            {
                throw new InvalidOperationException($"The package '{package.Name}' contains no AppxManifest.xml.");
            }
            var doc = AppxManifestDocument.Load(manifestPath);
            var oldVersion = doc.IdentityVersion;
            doc.IdentityVersion = version.ToString();
            doc.Save(manifestPath);
            taskContext.AddDebugMessage($"{UiSymbols.Note} Package version {version} (manifest: {oldVersion ?? "none"})");

            var output = new FileInfo(Path.Join(destinationDir.FullName, ReplaceVersionInFileName(package.Name, oldVersion, version)));
            await CreateMsixPackageFromFolderAsync(unpackDir, output, taskContext, cancellationToken);
            return output;
        }
        finally
        {
            TryDeleteDirectory(unpackDir);
        }
    }

    /// <summary>Replaces the <c>_&lt;version&gt;</c> segment of an SDK package file name (e.g. App_1.0.0.0_x64.msix).</summary>
    internal static string ReplaceVersionInFileName(string fileName, string? oldVersion, MsixVersion version)
    {
        if (string.IsNullOrEmpty(oldVersion))
        {
            return fileName;
        }

        foreach (var suffix in new[] { "_", "." })
        {
            var segment = $"_{oldVersion}{suffix}";
            var index = fileName.IndexOf(segment, StringComparison.OrdinalIgnoreCase);
            if (index >= 0)
            {
                return string.Concat(fileName.AsSpan(0, index), $"_{version}{suffix}", fileName.AsSpan(index + segment.Length));
            }
        }

        return fileName;
    }

    private static void TryDeleteDirectory(DirectoryInfo directory)
    {
        try
        {
            directory.Refresh();
            if (directory.Exists)
            {
                directory.Delete(recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            // Best-effort cleanup of a scratch directory.
        }
    }

    private async Task<CreateMsixPackageResult> DeliverNativeMsixCoreAsync(
        FileInfo producedMsix,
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
        CancellationToken cancellationToken)
    {
        // The produced package carries its own AppxManifest.xml; extract it for publisher resolution and
        // certificate/publisher validation, mirroring the folder-mode signing contract.
        var manifestTemp = new FileInfo(Path.Combine(Path.GetTempPath(), $"winapp-native-manifest-{Guid.NewGuid():N}.xml"));
        using (var archive = ZipFile.OpenRead(producedMsix.FullName))
        {
            var entry = archive.GetEntry("AppxManifest.xml")
                ?? throw new InvalidOperationException(
                    $"The produced package '{producedMsix.Name}' contains no AppxManifest.xml.");
            entry.ExtractToFile(manifestTemp.FullName, overwrite: true);
        }

        try
        {
            var manifestDoc = AppxManifestDocument.Load(manifestTemp.FullName);
            var extractedPublisher = publisher ?? manifestDoc.IdentityPublisher;

            var finalMsixPath = ResolveNativeDeliveryPath(producedMsix, output, name);
            if (!finalMsixPath.Directory!.Exists)
            {
                finalMsixPath.Directory.Create();
            }

            // Stage → sign → atomic replace: build the artifact at a sibling temp path (same directory, so
            // the final move is atomic) and move it over the destination only after signing succeeds. A
            // sign/validation failure therefore never clobbers an existing artifact (spec §5/§11). The SDK
            // package is already complete, so staging is a copy, never a repackage.
            var stagingMsix = CreateStagingSiblingPath(finalMsixPath);
            try
            {
                File.Copy(producedMsix.FullName, stagingMsix.FullName, overwrite: true);

                var signed = false;
                if (autoSign)
                {
                    await SignMsixPackageAsync(
                        finalMsixPath.Directory!, certPassword, generateDevCert, installDevCert,
                        Path.GetFileNameWithoutExtension(finalMsixPath.Name), extractedPublisher,
                        stagingMsix, certPath, manifestTemp, taskContext, cancellationToken, timestampUrl, certIfExists);
                    signed = true;
                }

                File.Move(stagingMsix.FullName, finalMsixPath.FullName, overwrite: true);
                taskContext.AddDebugMessage($"{UiSymbols.Package} Delivered native package to {finalMsixPath.FullName}");
                return new CreateMsixPackageResult(finalMsixPath, signed);
            }
            catch
            {
                try
                {
                    stagingMsix.Refresh();
                    if (stagingMsix.Exists)
                    {
                        stagingMsix.Delete();
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                {
                    // Best-effort cleanup of the staged (unpublished) artifact.
                }
                throw;
            }
        }
        finally
        {
            try
            {
                manifestTemp.Refresh();
                if (manifestTemp.Exists)
                {
                    manifestTemp.Delete();
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                // Best-effort cleanup of the extracted temp manifest.
            }
        }
    }

    /// <summary>
    /// Resolves the final delivery path for a native package. Folder-mode precedence: an explicit
    /// <c>--output</c> <c>.msix</c> file wins (over <c>--name</c>); an <c>--output</c> directory (or the
    /// current directory) hosts the file. <c>--name</c> overrides only the filename prefix, preserving the
    /// SDK's <c>_&lt;Version&gt;_&lt;arch&gt;.msix</c> suffix.
    /// </summary>
    private FileInfo ResolveNativeDeliveryPath(FileInfo producedMsix, FileInfo? output, string? name)
    {
        if (output != null
            && Path.HasExtension(output.Name)
            && string.Equals(Path.GetExtension(output.Name), ".msix", StringComparison.OrdinalIgnoreCase))
        {
            return output;
        }

        string fileName;
        if (name is { Length: > 0 })
        {
            // Sanitize the requested name to a bare MSIX identity token (no path separators), matching
            // folder-mode packaging, so --name can only set the filename prefix and never redirect the
            // artifact outside the selected destination directory.
            var cleanName = ManifestService.CleanPackageName(name);
            var produced = producedMsix.Name;
            var underscore = produced.IndexOf('_');
            fileName = underscore > 0 ? cleanName + produced[underscore..] : $"{cleanName}.msix";
        }
        else
        {
            fileName = producedMsix.Name;
        }

        var destinationDir = output?.FullName ?? currentDirectoryProvider.GetCurrentDirectoryInfo().FullName;
        return new FileInfo(Path.Combine(destinationDir, fileName));
    }
}
