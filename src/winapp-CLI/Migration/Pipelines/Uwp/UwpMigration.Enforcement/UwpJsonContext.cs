// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json;
using System.Text.Json.Serialization;
using WinAppMigration.Enforcement;

namespace UwpMigration.Enforcement;

[JsonSerializable(typeof(TodoExecutionProgressDocument))]
[JsonSerializable(typeof(TodoExecutionAssessment))]
[JsonSerializable(typeof(MigrationTodoProgressSummary))]
[JsonSerializable(typeof(DevelopmentResult))]
public partial class UwpJsonContext : JsonSerializerContext
{
    public static UwpJsonContext Shared { get; } =
        new(new JsonSerializerOptions(EnforcementStore.JsonOptions));
}
