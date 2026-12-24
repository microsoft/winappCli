// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using Microsoft.Windows.SDK.BuildTools.WinApp.UIAutomation;

namespace WinApp.UIAutomation.Probe;

internal sealed record ProbeWindowTarget(int ProcessId, long WindowHandle, DateTime ProcessStartedUtc);

internal sealed class UiProbeException(string code) : Exception(code);

internal sealed record WindowScrollObservation(
    string Status, string? Error, ProbeWindowTarget? Target = null, string? ContainerRuntimeId = null,
    double? BeforePercent = null, double? AfterPercent = null, DateTime? MeasuredUtc = null,
    long? ForegroundBeforeHandle = null, long? ForegroundAfterHandle = null,
    uint? ForegroundAfterProcessId = null, long? ForegroundAfterRoot = null, long? ForegroundAfterOwner = null,
    long? ForegroundBeforeRoot = null, UiDiagnosticScrollState? Before = null, UiDiagnosticScrollState? After = null);
