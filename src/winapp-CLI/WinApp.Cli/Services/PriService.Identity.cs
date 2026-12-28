// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using WinApp.Cli.ConsoleTasks;
using WinApp.Cli.Helpers;
using WinApp.Cli.Tools;

namespace WinApp.Cli.Services;

internal partial class PriService
{
    // Re-indexes an existing PRI as-is: same resources and qualifiers, new package name.
    private const string IdentityReindexConfig = """
        <?xml version="1.0" encoding="utf-8"?>
        <resources targetOsVersion="10.0.0" majorVersion="1">
          <index root="\" startIndexAt="original.pri">
            <indexer-config type="PRI" />
          </index>
        </resources>
        """;

    public async Task ReindexIdentityAsync(
        DirectoryInfo layout,
        string packageName,
        TaskContext taskContext,
        CancellationToken cancellationToken = default)
    {
        // The name goes on the makepri command line, so it must not carry quotes or switches.
        if (!DevelopmentIdentityHelper.IsValidPackageName(packageName))
        {
            throw new ArgumentException($"'{packageName}' is not a valid package name.", nameof(packageName));
        }

        var priPath = Path.Join(layout.FullName, "resources.pri");
        if (!File.Exists(priPath))
        {
            return;
        }

        // Outside the layout so nothing here is registered as app payload.
        var work = Directory.CreateTempSubdirectory("winapp-pri-");
        try
        {
            var input = work.CreateSubdirectory("input");
            File.Copy(priPath, Path.Join(input.FullName, "original.pri"));
            var config = Path.Join(work.FullName, "reindex.xml");
            await File.WriteAllTextAsync(config, IdentityReindexConfig, cancellationToken);
            var output = Path.Join(work.FullName, "resources.pri");

            var arguments = $@"new /pr ""{ToolPath(input.FullName)}"" /cf ""{ToolPath(config)}"" /in ""{packageName}"" /of ""{ToolPath(output)}"" /o";
            await buildToolsService.RunBuildToolAsync(new MakePriTool(), arguments, taskContext, cancellationToken: cancellationToken);
            if (!File.Exists(output) || new FileInfo(output).Length == 0)
            {
                throw new InvalidOperationException(
                    "MakePri did not produce resources.pri for the unique identity. Rebuild the app, or run without --unique-identity.");
            }

            // Replaces the layout's entry rather than writing through a linked destination.
            AtomicFile.Copy(output, priPath);
            taskContext.AddDebugMessage($"{UiSymbols.Files} Re-indexed resources.pri for {packageName}");
        }
        finally
        {
            try
            {
                work.Delete(recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                taskContext.AddDebugMessage($"Could not remove '{work.FullName}': {ex.Message}");
            }
        }
    }

    // Keeps everything the existing PRI indexes and adds the listed files, parsing MRT qualifiers
    // (scale-200, targetsize-24_altform-unplated) from their names.
    private const string MergeAssetsConfig = """
        <?xml version="1.0" encoding="utf-8"?>
        <resources targetOsVersion="10.0.0" majorVersion="1">
          <index root="\" startIndexAt="original.pri">
            <default>
              <qualifier name="Language" value="en-US" />
              <qualifier name="Scale" value="200" />
            </default>
            <indexer-config type="PRI" />
          </index>
          <index root="\" startIndexAt="assets.resfiles">
            <default>
              <qualifier name="Language" value="en-US" />
              <qualifier name="Scale" value="200" />
            </default>
            <indexer-config type="resfiles" qualifierDelimiter="." />
          </index>
        </resources>
        """;

    // Same as MergeAssetsConfig, plus folder/resw indexers when loose .resw files are merged alongside assets.
    private const string MergeAssetsAndStringsConfig = """
        <?xml version="1.0" encoding="utf-8"?>
        <resources targetOsVersion="10.0.0" majorVersion="1">
          <index root="\" startIndexAt="original.pri">
            <default>
              <qualifier name="Language" value="en-US" />
              <qualifier name="Scale" value="200" />
            </default>
            <indexer-config type="PRI" />
          </index>
          <index root="\" startIndexAt="assets.resfiles">
            <default>
              <qualifier name="Language" value="en-US" />
              <qualifier name="Scale" value="200" />
            </default>
            <indexer-config type="folder" foldernameAsQualifier="true" filenameAsQualifier="true" qualifierDelimiter="." />
            <indexer-config type="resw" convertDotsToSlashes="true" initialPath="" />
            <indexer-config type="resfiles" qualifierDelimiter="." />
          </index>
        </resources>
        """;

    public async Task<bool> MergeAssetsIntoPriAsync(
        DirectoryInfo layout,
        string packageName,
        IEnumerable<string> assetRelativePaths,
        TaskContext taskContext,
        IEnumerable<string>? reswRelativePaths = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(assetRelativePaths);
        if (!DevelopmentIdentityHelper.IsValidPackageName(packageName))
        {
            throw new ArgumentException($"'{packageName}' is not a valid package name.", nameof(packageName));
        }

        var priPath = Path.Join(layout.FullName, "resources.pri");
        if (!File.Exists(priPath))
        {
            return false;
        }

        var layoutRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(layout.FullName)) + Path.DirectorySeparatorChar;
        var assets = assetRelativePaths
            .Where(path => MrtAssetHelper.PriIncludedExtensions.Contains(Path.GetExtension(path)))
            .Select(path => path.Replace('/', Path.DirectorySeparatorChar))
            .Where(path => !Path.IsPathRooted(path))
            .Where(path =>
            {
                var full = Path.GetFullPath(Path.Join(layoutRoot, path));
                return full.StartsWith(layoutRoot, StringComparison.OrdinalIgnoreCase) && File.Exists(full);
            })
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var reswFiles = (reswRelativePaths ?? [])
            .Where(path => string.Equals(Path.GetExtension(path), ".resw", StringComparison.OrdinalIgnoreCase))
            .Select(path => path.Replace('/', Path.DirectorySeparatorChar))
            .Where(path => !Path.IsPathRooted(path))
            .Where(path =>
            {
                var full = Path.GetFullPath(Path.Join(layoutRoot, path));
                return full.StartsWith(layoutRoot, StringComparison.OrdinalIgnoreCase) && File.Exists(full);
            })
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var entries = assets
            .Concat(reswFiles)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (entries.Count == 0)
        {
            return false;
        }

        // Outside the layout so nothing here is registered as app payload. The files are copied in so
        // the resfiles paths and the merged PRI's file references stay relative to the layout root.
        var work = Directory.CreateTempSubdirectory("winapp-pri-");
        try
        {
            var input = work.CreateSubdirectory("input");
            File.Copy(priPath, Path.Join(input.FullName, "original.pri"));
            foreach (var entry in entries)
            {
                var target = Path.Join(input.FullName, entry);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(Path.Join(layoutRoot, entry), target);
            }

            await File.WriteAllLinesAsync(Path.Join(input.FullName, "assets.resfiles"), entries, cancellationToken);
            var config = Path.Join(work.FullName, "merge.xml");
            await File.WriteAllTextAsync(config, reswFiles.Count > 0 ? MergeAssetsAndStringsConfig : MergeAssetsConfig, cancellationToken);
            var output = Path.Join(work.FullName, "resources.pri");

            var arguments = $@"new /pr ""{ToolPath(input.FullName)}"" /cf ""{ToolPath(config)}"" /in ""{packageName}"" /of ""{ToolPath(output)}"" /o";
            await buildToolsService.RunBuildToolAsync(new MakePriTool(), arguments, taskContext, cancellationToken: cancellationToken);
            if (!File.Exists(output) || new FileInfo(output).Length == 0)
            {
                throw new InvalidOperationException("MakePri did not produce a merged resources.pri.");
            }

            AtomicFile.Copy(output, priPath);
            taskContext.AddDebugMessage($"{UiSymbols.Files} Added {entries.Count} resource(s) to resources.pri");
            return true;
        }
        finally
        {
            try
            {
                work.Delete(recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                taskContext.AddDebugMessage($"Could not remove '{work.FullName}': {ex.Message}");
            }
        }
    }

    private static string ToolPath(string path) => LongPathHelper.EnsureExtendedLengthPrefix(path);
}
