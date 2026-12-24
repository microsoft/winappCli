// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

namespace WinApp.UIAutomation.Probe;

internal static class Program
{
    [MTAThread]
    internal static Task<int> Main(string[] args) => WindowScrollProbe.RunAsync(args);
}
