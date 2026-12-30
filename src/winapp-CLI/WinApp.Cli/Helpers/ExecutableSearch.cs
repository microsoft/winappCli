// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics;

namespace WinApp.Cli.Helpers;

/// <summary>
/// Keeps Windows from looking in the current directory when winapp starts a program by name alone.
/// </summary>
/// <remarks>
/// winapp launches every tool by its absolute path. Setting <c>NoDefaultCurrentDirectoryInExePath</c>
/// for the winapp process is a second line of defense, so a launch that names only a program still
/// searches <c>PATH</c> and never the folder winapp was started from.
/// The setting is winapp's own: <see cref="ApplyToChild"/> removes it from builds, apps and commands
/// winapp starts for the user, so their scripts keep the lookup behavior they had before.
/// </remarks>
internal static class ExecutableSearch
{
    internal const string NoCurrentDirectoryVariable = "NoDefaultCurrentDirectoryInExePath";

    private static int s_applied;
    private static bool s_userSet;

    /// <summary>Sets the variable for this process. Later calls do nothing.</summary>
    public static void ExcludeCurrentDirectory()
    {
        if (Interlocked.Exchange(ref s_applied, 1) == 1)
        {
            return;
        }

        s_userSet = Environment.GetEnvironmentVariable(NoCurrentDirectoryVariable) is not null;
        if (!s_userSet)
        {
            Environment.SetEnvironmentVariable(NoCurrentDirectoryVariable, "1");
        }
    }

    /// <summary>
    /// Gives a child the environment it would have had without <see cref="ExcludeCurrentDirectory"/>.
    /// Does nothing when the variable came from the user or was never set by winapp.
    /// </summary>
    public static void ApplyToChild(ProcessStartInfo startInfo)
    {
        if (Volatile.Read(ref s_applied) == 1 && !s_userSet)
        {
            startInfo.Environment.Remove(NoCurrentDirectoryVariable);
        }
    }
}
