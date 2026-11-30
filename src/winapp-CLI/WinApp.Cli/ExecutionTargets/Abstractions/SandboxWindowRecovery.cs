// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

namespace WinApp.Cli.ExecutionTargets.Abstractions;

/// <summary>What to tell a user whose Sandbox has no window they can see.</summary>
/// <remarks>
/// <para>
/// Only for a Sandbox with no usable window on the user's desktop. When a window is there but the
/// guest is not taking input yet, a retry would find that window and change nothing.
/// </para>
/// <para>
/// The recovery is a winapp retry, never <c>wsb connect</c>. Preparing an interactive command
/// opens the Sandbox window on the user's desktop when none is visible there, even when winapp
/// runs on an agent tool's private desktop, while <c>wsb connect</c> run from such a tool opens
/// the window on that private desktop and hides the Sandbox again.
/// </para>
/// </remarks>
internal static class SandboxWindowRecovery
{
    /// <summary>The instruction for a Sandbox with no usable window on the user's desktop.</summary>
    public const string UserAction = "Retry the command; winapp reopens the Sandbox window on your desktop.";

    /// <summary>
    /// The instruction for a Sandbox whose window is open but whose guest is not accepting input yet.
    /// </summary>
    public const string WaitAction =
        "Wait until the Windows Sandbox window shows the Windows desktop, then retry. " +
        "If the window shows an error, follow its instructions.";
}
