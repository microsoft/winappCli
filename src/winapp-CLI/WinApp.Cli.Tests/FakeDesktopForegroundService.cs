// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using WinApp.Cli.Helpers;

namespace WinApp.Cli.Tests;

/// <summary>
/// Records foreground and restore requests instead of performing them, so tests can assert that a
/// command asks for the foreground only inside a desktop-sensitive section, and never before its
/// foreground validation has run (spec §13).
/// </summary>
internal sealed class FakeDesktopForegroundService : IDesktopForegroundService
{
    /// <summary>Window handles passed to <see cref="RequestForeground"/>, in order.</summary>
    public List<long> ForegroundRequests { get; } = [];

    /// <summary>Window handles passed to <see cref="Restore"/>, in order.</summary>
    public List<long> RestoreRequests { get; } = [];

    /// <summary>Window handles passed to <see cref="ShowWithoutActivation"/>, in order.</summary>
    public List<long> ShowWithoutActivationRequests { get; } = [];

    /// <summary>Handles this fake reports as minimized, so a test can drive the restore path.</summary>
    public HashSet<long> MinimizedWindows { get; } = [];

    /// <summary>
    /// Reports every window as minimized, so a test can force the restore path without having to know
    /// which handle the fake session happens to resolve to.
    /// </summary>
    public bool AllWindowsMinimized { get; set; }

    public Action<long>? OnRequestForeground { get; set; }

    /// <summary>Whether the last <see cref="RequestForeground"/> call allowed a retry.</summary>
    public bool? LastRequestAllowedRetry { get; private set; }

    public bool RequestForeground(long hwnd, bool retryIfRefused = false)
    {
        ForegroundRequests.Add(hwnd);
        LastRequestAllowedRetry = retryIfRefused;
        OnRequestForeground?.Invoke(hwnd);
        return ForegroundRequestSucceeds;
    }

    /// <summary>
    /// Whether <see cref="IsForeground"/> reports success. Defaults to <see langword="true"/> so the
    /// ordinary "activation took" path is what tests get without opting in; set to
    /// <see langword="false"/> to simulate Windows refusing the activation (focus-stealing prevention,
    /// a decoy window grabbing focus) and prove a screen capture refuses instead of recording the
    /// wrong window.
    /// </summary>
    public bool ForegroundRequestSucceeds { get; set; } = true;

    /// <summary>Window handles passed to <see cref="IsForeground"/>, in order.</summary>
    public List<long> ForegroundChecks { get; } = [];
    public Func<long, bool>? CheckForeground { get; set; }

    public bool IsForeground(long hwnd)
    {
        ForegroundChecks.Add(hwnd);
        return CheckForeground?.Invoke(hwnd) ?? ForegroundRequestSucceeds;
    }

    public bool IsMinimized(long hwnd) => AllWindowsMinimized || MinimizedWindows.Contains(hwnd);

    public void Restore(long hwnd)
    {
        RestoreRequests.Add(hwnd);
        MinimizedWindows.Remove(hwnd);
    }

    public void ShowWithoutActivation(long hwnd) => ShowWithoutActivationRequests.Add(hwnd);
}
