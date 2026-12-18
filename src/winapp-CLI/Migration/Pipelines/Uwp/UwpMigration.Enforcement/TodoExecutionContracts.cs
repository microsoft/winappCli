// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json.Serialization;
using UwpMigration.Contracts;
using WinAppMigration.Enforcement;

namespace UwpMigration.Enforcement;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class TodoExecutionProgressDocument
{
    public const string CurrentSchemaVersion = "3.1";

    [JsonRequired, JsonPropertyName("schemaVersion")]
    public string SchemaVersion { get; set; } = CurrentSchemaVersion;

    [JsonRequired, JsonPropertyName("todos")]
    public List<TodoExecutionProgress> Todos { get; set; } = [];

    [JsonPropertyName("firstDevelopmentStartedAt")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTimeOffset? FirstDevelopmentStartedAt { get; set; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed partial class TodoExecutionProgress
{
    [JsonPropertyName("todoId")]
    public required string TodoId { get; set; }

    [JsonPropertyName("attempt")]
    public int Attempt { get; set; }

    [JsonPropertyName("events")]
    public List<TodoExecutionEvent> Events { get; set; } = [];
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed partial class TodoExecutionEvent
{
    [JsonPropertyName("sequence")]
    public int Sequence { get; set; }

    [JsonPropertyName("attempt")]
    public int Attempt { get; set; }

    [JsonPropertyName("kind")]
    public required string Kind { get; set; }

    [JsonPropertyName("outcome")]
    public required string Outcome { get; set; }

    [JsonPropertyName("summary")]
    public required string Summary { get; set; }

    [JsonPropertyName("failureSignature")]
    public string? FailureSignature { get; set; }

    [JsonPropertyName("retryCondition")]
    public string? RetryCondition { get; set; }

    [JsonPropertyName("evidence")]
    public List<string> Evidence { get; set; } = [];

    [JsonPropertyName("recordedAt")]
    public DateTimeOffset RecordedAt { get; set; }
}

public sealed class TodoExecutionAssessment
{
    [JsonPropertyName("schemaVersion")]
    public string SchemaVersion { get; set; } =
        TodoExecutionProgressDocument.CurrentSchemaVersion;

    [JsonPropertyName("todo")]
    public required MigrationTodo Todo { get; set; }

    [JsonPropertyName("implementationStatus")]
    public required string ImplementationStatus { get; set; }

    [JsonPropertyName("verificationStatus")]
    public required string VerificationStatus { get; set; }

    [JsonPropertyName("verificationScope")]
    public string VerificationScope { get; init; } = "implementation-bookkeeping";

    [JsonPropertyName("attempt")]
    public int Attempt { get; set; }

    [JsonPropertyName("history")]
    public List<TodoExecutionEvent> History { get; set; } = [];

    [JsonPropertyName("humanValidationItems")]
    public List<HumanValidationItem> HumanValidationItems { get; set; } = [];

    [JsonPropertyName("nextOperation")]
    public required string NextOperation { get; set; }

    [JsonPropertyName("nextCommand")]
    public required string NextCommand { get; set; }
}

public sealed class TodoStatusSummary
{
    [JsonPropertyName("schemaVersion")]
    public string SchemaVersion { get; set; } = "1.0";

    [JsonPropertyName("phase")]
    public required string Phase { get; set; }

    [JsonPropertyName("todos")]
    public required MigrationTodoProgressSummary Todos { get; set; }

    [JsonPropertyName("totalAttempts")]
    public int TotalAttempts { get; set; }

    [JsonPropertyName("pendingFirstPass")]
    public int PendingFirstPass { get; set; }

    [JsonPropertyName("firstDevelopmentStartedAt")]
    public DateTimeOffset? FirstDevelopmentStartedAt { get; set; }

    [JsonPropertyName("currentAction")]
    public required string CurrentAction { get; set; }

    [JsonPropertyName("nextCheckpoint")]
    public required string NextCheckpoint { get; set; }

    [JsonPropertyName("latestFailureSignature")]
    public string? LatestFailureSignature { get; set; }

    [JsonPropertyName("items")]
    public List<TodoIndexItem> Items { get; set; } = [];
}

public sealed class TodoIndexItem
{
    [JsonPropertyName("id")]
    public required string Id { get; init; }

    [JsonPropertyName("summary")]
    public required string Summary { get; init; }

    [JsonPropertyName("priority")]
    public required string Priority { get; init; }

    [JsonPropertyName("implementationStatus")]
    public required string ImplementationStatus { get; init; }

    [JsonPropertyName("locationCount")]
    public int LocationCount { get; init; }
}

public sealed class MigrationTodoProgressSummary
{
    [JsonPropertyName("required")]
    public int Required { get; set; }

    [JsonPropertyName("pendingImplementation")]
    public int PendingImplementation { get; set; }

    [JsonPropertyName("implemented")]
    public int Implemented { get; set; }

}
