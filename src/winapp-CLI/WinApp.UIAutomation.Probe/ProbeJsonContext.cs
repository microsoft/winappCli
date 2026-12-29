// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json.Serialization;

namespace WinApp.UIAutomation.Probe;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(WindowScrollObservation))]
[JsonSerializable(typeof(WindowExplorationObservation))]
internal sealed partial class ProbeJsonContext : JsonSerializerContext;
