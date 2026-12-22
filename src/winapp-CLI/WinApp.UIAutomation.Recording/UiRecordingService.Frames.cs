// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Runtime.InteropServices;
using SkiaSharp;

using Microsoft.Windows.SDK.BuildTools.WinApp.UIAutomation;

namespace Microsoft.Windows.SDK.BuildTools.WinApp.UIAutomation.Recording;

internal sealed partial class UiRecordingService
{
    // Media Foundation rejects H.264 frames smaller than 64 pixels.
    private const int MfH264MinWidth = 64;
    private const int MfH264MinHeight = 64;

    private sealed class RecordFrameArtifactSetup
    {
        public required RecordOptions Options { get; init; }
        public required int EncoderWidth { get; init; }
        public required int EncoderHeight { get; init; }
        public RecordTrimPlan? WindowCrop { get; init; }
        public int Background { get; init; }
        public CaptureCoordinates? Coordinates { get; init; }
    }

    private RecordFrameArtifactCoordinator CreateRecordFrameArtifactCoordinator(
        RecordFrameArtifactSetup setup)
    {
        return RecordFrameArtifactCoordinator.Create(new RecordFrameBundleConfiguration
        {
            FinalDirectory = setup.Options.FramesDirectory!,
            VideoPath = setup.Options.OutputPath,
            Width = setup.EncoderWidth,
            Height = setup.EncoderHeight,
            WindowCrop = setup.WindowCrop,
            Background = setup.Background,
            Coordinates = setup.Coordinates,
            Requested = new RecordFrameRequestManifest
            {
                DurationSec = setup.Options.DurationSec,
                Fps = setup.Options.Fps,
                MaxEdge = setup.Options.MaxEdge,
                Cursor = setup.Options.Cursor ? true : null,
                ClickHighlight = setup.Options.Cursor ? setup.Options.ClickHighlight : null,
            },
            Logger = _logger,
        });
    }

    internal static CaptureCoordinates DescribeCoordinates(
        PointerRect sourceBounds, int encoderWidth, int encoderHeight, int displayWidth, int displayHeight)
    {
        var (x, y, width, height) = CaptureGeometry.ComputeFittedContentRect(
            sourceBounds.Right - sourceBounds.Left, sourceBounds.Bottom - sourceBounds.Top,
            encoderWidth, encoderHeight, displayWidth, displayHeight);
        return new CaptureCoordinates
        {
            SourceBounds = sourceBounds,
            ContentRect = new PointerRect(x, y, x + width, y + height),
        };
    }

    /// <summary>Computes even content and encoder sizes, padding to Media Foundation's minimum.</summary>
    internal static (int EncoderW, int EncoderH, int DisplayW, int DisplayH) ComputeTargetSize(int width, int height, int maxEdge)
    {
        var scale = 1.0;
        var longest = Math.Max(width, height);
        if (maxEdge > 0 && longest > maxEdge)
        {
            scale = (double)maxEdge / longest;
        }

        int displayW, displayH;
        if (maxEdge > 0 && longest > maxEdge)
        {
            var evenMaxEdge = EvenFloor(maxEdge);
            if (width >= height)
            {
                displayW = evenMaxEdge;
                displayH = Math.Min(EvenRound(height * scale), evenMaxEdge);
            }
            else
            {
                displayH = evenMaxEdge;
                displayW = Math.Min(EvenRound(width * scale), evenMaxEdge);
            }
        }
        else
        {
            displayW = EvenRound(width * scale);
            displayH = EvenRound(height * scale);
        }

        var encoderW = Math.Max(displayW, MfH264MinWidth);
        var encoderH = Math.Max(displayH, MfH264MinHeight);
        return (encoderW, encoderH, displayW, displayH);

        static int EvenRound(double value)
            => Math.Max(2, (int)(Math.Round(value / 2.0, MidpointRounding.AwayFromZero) * 2));

        static int EvenFloor(int value)
            => Math.Max(2, value % 2 == 0 ? value : value - 1);
    }

    /// <summary>
    /// Crops and scales BGRA pixels, centering content when padding is required. A non-black
    /// <c>background</c> (0xRRGGBB) shows through transparent pixels, such as the empty border around a
    /// window and the soft shadows of its menus; black keeps the original pixels as they are.
    /// </summary>
    internal static byte[] ProcessFrame(
        byte[] source, int sourceWidth, int sourceHeight,
        int cropX, int cropY, int cropW, int cropH,
        int encoderWidth, int encoderHeight,
        int displayWidth, int displayHeight,
        int? background = null)
    {
        // Over black, a transparent pixel looks the same as its own color, so only other colors need blending.
        var blend = background is { } color && (color & 0xFFFFFF) != 0;
        if (!blend && !RequiresFrameTransform(
                sourceWidth,
                sourceHeight,
                cropX,
                cropY,
                cropW,
                cropH,
                encoderWidth,
                encoderHeight,
                displayWidth,
                displayHeight)
            && source.Length == encoderWidth * encoderHeight * 4)
        {
            return source;
        }

        (cropX, cropY, cropW, cropH) = ClampCropRect(
            cropX,
            cropY,
            cropW,
            cropH,
            sourceWidth,
            sourceHeight);

        var srcInfo = new SKImageInfo(sourceWidth, sourceHeight, SKColorType.Bgra8888, blend ? SKAlphaType.Premul : SKAlphaType.Opaque);
        using var srcBitmap = new SKBitmap(srcInfo);
        Marshal.Copy(source, 0, srcBitmap.GetPixels(), Math.Min(source.Length, srcInfo.BytesSize));

        var dstInfo = new SKImageInfo(encoderWidth, encoderHeight, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using var dstBitmap = new SKBitmap(dstInfo);
        using (var canvas = new SKCanvas(dstBitmap))
        {
            canvas.Clear(blend ? new SKColor((uint)(0xFF000000 | (uint)background!.Value)) : SKColors.Black);
            var (offsetX, offsetY, fitW, fitH) = CaptureGeometry.ComputeFittedContentRect(
                cropW, cropH, encoderWidth, encoderHeight, displayWidth, displayHeight);
            var srcRect = SKRect.Create(cropX, cropY, cropW, cropH);
            var dstRect = SKRect.Create(offsetX, offsetY, fitW, fitH);

            // SkiaSharp's own mapping for the SKFilterQuality.Medium this used to pass, so resample
            // quality is unchanged.
            var sampling = new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear);
            using var paint = new SKPaint { IsAntialias = false };
            using var srcImage = SKImage.FromBitmap(srcBitmap);
            canvas.DrawImage(srcImage, srcRect, dstRect, sampling, paint);
        }

        var output = new byte[dstInfo.BytesSize];
        Marshal.Copy(dstBitmap.GetPixels(), output, 0, output.Length);
        return output;
    }

    internal static bool RequiresFrameTransform(
        int sourceWidth,
        int sourceHeight,
        int cropX,
        int cropY,
        int cropW,
        int cropH,
        int encoderWidth,
        int encoderHeight,
        int displayWidth,
        int displayHeight)
        => cropX != 0
            || cropY != 0
            || cropW != sourceWidth
            || cropH != sourceHeight
            || encoderWidth != sourceWidth
            || encoderHeight != sourceHeight
            || displayWidth != encoderWidth
            || displayHeight != encoderHeight;

    internal static (int X, int Y, int Width, int Height) ClampCropRect(
        int cropX,
        int cropY,
        int cropW,
        int cropH,
        int sourceWidth,
        int sourceHeight)
    {
        cropX = Math.Clamp(cropX, 0, Math.Max(0, sourceWidth - 1));
        cropY = Math.Clamp(cropY, 0, Math.Max(0, sourceHeight - 1));
        cropW = Math.Clamp(cropW, 1, sourceWidth - cropX);
        cropH = Math.Clamp(cropH, 1, sourceHeight - cropY);
        return (cropX, cropY, cropW, cropH);
    }
}
