// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using Microsoft.Extensions.Logging;
using System.CommandLine;
using System.CommandLine.Invocation;
using WinApp.Cli.Helpers;
using WinApp.Cli.Services;
using WinApp.Cli.Telemetry.Events;

namespace WinApp.Cli.Commands;

internal class ManifestUpdateAssetsCommand : Command, IShortDescription
{
    public string ShortDescription => "Update image assets from source image";

    public static Argument<FileInfo> ImageArgument { get; }
    public static Option<FileInfo> ManifestOption { get; }
    public static Option<FileInfo> LightImageOption { get; }

    static ManifestUpdateAssetsCommand()
    {
        ImageArgument = new Argument<FileInfo>("image-path")
        {
            Description = "Path to source image file (SVG, PNG, ICO, JPG, BMP, GIF)"
        };
        ImageArgument.AcceptExistingOnly();

        ManifestOption = new Option<FileInfo>("--manifest")
        {
            Description = "Path to Package.appxmanifest or appxmanifest.xml file (default: search current directory)"
        };
        ManifestOption.AcceptExistingOnly();

        LightImageOption = new Option<FileInfo>("--light-image")
        {
            Description = "Path to source image for light theme variants (SVG, PNG, ICO, JPG, BMP, GIF)"
        };
        LightImageOption.AcceptExistingOnly();
    }

    public ManifestUpdateAssetsCommand() : base("update-assets", "Generate new assets for images referenced in a Package.appxmanifest from a single source image. Source image should be at least 400x400 pixels.")
    {
        Arguments.Add(ImageArgument);
        Options.Add(ManifestOption);
        Options.Add(LightImageOption);
    }

    public class Handler(IManifestService manifestService, ICurrentDirectoryProvider currentDirectoryProvider, IStatusService statusService, IProjectContextDetector projectContextDetector, ILogger<ManifestUpdateAssetsCommand> logger) : AsynchronousCommandLineAction
    {
        public override async Task<int> InvokeAsync(ParseResult parseResult, CancellationToken cancellationToken = default)
        {
            // ImageArgument is a required argument (arity ExactlyOne), so the parser rejects a
            // missing value before the handler runs — GetValue never returns null here.
            var imagePath = parseResult.GetValue(ImageArgument)!;
            var manifestPath = parseResult.GetValue(ManifestOption);
            var lightImagePath = parseResult.GetValue(LightImageOption);

            // If manifest path is not provided, try to find it in the current directory
            if (manifestPath == null)
            {
                manifestPath = MsixService.FindProjectManifest(currentDirectoryProvider);
                if (manifestPath == null)
                {
                    logger.LogError("{UISymbol} Could not find Package.appxmanifest or appxmanifest.xml in current directory or parent directories", UiSymbols.Error);
                    return 1;
                }

                logger.LogDebug("Found manifest at: {ManifestPath}", manifestPath.FullName);
            }

            ProjectContextEvent.Log("manifest update-assets", () =>
                projectContextDetector.DetectDirectory(manifestPath.Directory!, ProjectTargetKind.Manifest));

            return await statusService.ExecuteWithStatusAsync("Updating manifest assets", async (taskContext, cancellationToken) =>
            {
                try
                {
                    await manifestService.UpdateManifestAssetsAsync(manifestPath, imagePath, taskContext, lightImagePath, cancellationToken);
                    return (0, "Successfully updated assets for manifest.");
                }
                catch (Exception ex)
                {
                    return (1, $"{UiSymbols.Error} Error updating assets: {ex.GetBaseException().Message}");
                }
            }, cancellationToken);
        }
    }
}
