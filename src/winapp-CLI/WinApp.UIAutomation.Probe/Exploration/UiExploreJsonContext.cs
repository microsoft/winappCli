// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json.Serialization;

namespace WinApp.UIAutomation.Probe.Exploration;

[JsonSerializable(typeof(UiExploreReport))]
[JsonSerializable(typeof(UiExploreStepResult))]
[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, MaxDepth = 256)]
internal partial class UiExploreJsonContext : JsonSerializerContext;
