// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Runtime.ExceptionServices;

namespace Microsoft.Windows.SDK.BuildTools.WinApp.UIAutomation;

/// <summary>Runs UI Automation calls that focus the element before acting on it.</summary>
internal static class FocusingCall
{
    /// <summary>Runs <paramref name="call"/> on a new thread and waits for it to finish.</summary>
    /// <remarks>
    /// When Windows refuses to bring the target forward, UI Automation presses a fake hotkey and waits
    /// for it on the calling thread. That wait is meant to last 2 seconds, but if another message is
    /// sent to a window the thread owns, it never ends (issue #1665). Callers can own such a window
    /// without knowing it: taking a screenshot leaves one on the thread. A new thread owns none.
    /// </remarks>
    internal static void Run(Action call)
    {
        ExceptionDispatchInfo? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                call();
            }
            catch (Exception ex)
            {
                error = ExceptionDispatchInfo.Capture(ex);
            }
        })
        {
            IsBackground = true,
            Name = "UIA focusing call",
        };
        thread.Start();
        thread.Join();
        error?.Throw();
    }
}
