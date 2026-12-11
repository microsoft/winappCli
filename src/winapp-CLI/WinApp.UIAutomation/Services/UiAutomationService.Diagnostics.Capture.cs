// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;

namespace Microsoft.Windows.SDK.BuildTools.WinApp.UIAutomation;

internal sealed record UiDiagnosticFrame(
    DateTime CapturedUtc, UiDiagnosticBounds Bounds, int Width, int Height, byte[] Pixels);

internal sealed partial class UiAutomationService
{
    internal UiDiagnosticFrame CaptureDiagnosticWindow(long windowHandle, int processId, UiDiagnosticSnapshot evidence)
    {
        var hwnd = new HWND((nint)windowHandle);
        var expectedRoot = evidence.Elements.SingleOrDefault(element => element.ParentId is null)?.RuntimeId;
        if (expectedRoot is null) { throw new InvalidOperationException("metadata_unavailable"); }
        var previous = SetDiagnosticDpiContext(-4);
        if (previous == 0) { throw new InvalidOperationException("physical_coordinates_unavailable"); }
        try
        {
            void VerifyTarget()
            {
                var root = _automation.ElementFromHandle(hwnd);
                if (root.get_CurrentProcessId() != processId || DiagnosticRuntimeId(root) != expectedRoot
                    || (nint)root.get_CurrentNativeWindowHandle() != (nint)hwnd
                    || DiagnosticWindowDpi((nint)hwnd) != evidence.Dpi)
                {
                    throw new InvalidOperationException("target_changed");
                }
                if (PInvoke.IsIconic(hwnd)) { throw new InvalidOperationException("window_minimized"); }
                if (!PInvoke.IsWindowVisible(hwnd)) { throw new InvalidOperationException("window_not_visible"); }
                if (!GetDiagnosticDisplayAffinity(hwnd, out var affinity) || affinity != 0)
                {
                    throw new InvalidOperationException("capture_protected_or_unknown");
                }
            }

            VerifyTarget();
            if (!PInvoke.GetWindowRect(hwnd, out var before)) { throw new InvalidOperationException("bounds_unavailable"); }
            var width = checked(before.right - before.left);
            var height = checked(before.bottom - before.top);
            if (width <= 0 || height <= 0 || (long)width * height > 16_000_000)
            {
                throw new InvalidOperationException("capture_size_unsupported");
            }
            // WM_PRINT uses the target's DPI coordinate space; screen bounds above are physical.
            var targetContext = GetDiagnosticWindowDpiContext(hwnd);
            var physicalContext = targetContext == 0 ? 0 : SetDiagnosticDpiContext(targetContext);
            if (physicalContext == 0) { throw new InvalidOperationException("rendering_coordinates_unavailable"); }
            byte[] pixels;
            int sourceWidth;
            int sourceHeight;
            try
            {
                if (!PInvoke.GetWindowRect(hwnd, out var logical)) { throw new InvalidOperationException("bounds_unavailable"); }
                sourceWidth = checked(logical.right - logical.left);
                sourceHeight = checked(logical.bottom - logical.top);
                if (sourceWidth <= 0 || sourceHeight <= 0 || (long)sourceWidth * sourceHeight > 16_000_000)
                {
                    throw new InvalidOperationException("capture_size_unsupported");
                }
                // This helper validates painting without activation, restoration, or screen capture.
                pixels = PrintWindowCaptureHelper.CaptureValidatedPixels(hwnd, sourceWidth, sourceHeight);
            }
            finally { SetDiagnosticDpiContext(physicalContext); }
            VerifyTarget();
            if (!PInvoke.GetWindowRect(hwnd, out var after) || before.left != after.left || before.top != after.top
                || before.right != after.right || before.bottom != after.bottom)
            {
                throw new InvalidOperationException("window_moved_or_resized");
            }
            if (sourceWidth != width || sourceHeight != height)
            {
                var scaled = new byte[checked(width * height * 4)];
                for (var y = 0; y < height; y++)
                {
                    for (var x = 0; x < width; x++)
                    {
                        var input = checked((int)(((long)y * sourceHeight / height * sourceWidth + (long)x * sourceWidth / width) * 4));
                        Buffer.BlockCopy(pixels, input, scaled, (y * width + x) * 4, 4);
                    }
                }
                pixels = scaled;
            }
            if (Enumerable.Range(0, width * height).All(index =>
                pixels[index * 4] == pixels[0] && pixels[index * 4 + 1] == pixels[1] && pixels[index * 4 + 2] == pixels[2]))
            {
                throw new InvalidOperationException("uniform_frame");
            }
            return new(DateTime.UtcNow, new(before.left, before.top, width, height), width, height, pixels);
        }
        finally { SetDiagnosticDpiContext(previous); }
    }

    [LibraryImport("user32.dll", EntryPoint = "SetThreadDpiAwarenessContext")]
    private static partial nint SetDiagnosticDpiContext(nint context);

    [LibraryImport("user32.dll", EntryPoint = "GetWindowDpiAwarenessContext")]
    private static partial nint GetDiagnosticWindowDpiContext(HWND window);

    [LibraryImport("user32.dll", EntryPoint = "GetWindowDisplayAffinity")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetDiagnosticDisplayAffinity(HWND window, out uint affinity);
}
