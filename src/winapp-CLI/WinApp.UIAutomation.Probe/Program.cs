// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

namespace WinApp.UIAutomation.Probe;

internal static class Program
{
    [MTAThread]
    internal static Task<int> Main(string[] args) =>
        args.Length > 0 && args[0] is "--discover-window" or "--select-tab-window" or "--navigate-window"
            ? WindowExplorationProbe.RunAsync(args) : WindowScrollProbe.RunAsync(args);
}
