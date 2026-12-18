// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json.Serialization;

namespace WinAppMigration.Enforcement;

public sealed class DiagnosticGroup
{
    [JsonPropertyName("severity")]
    public required string Severity { get; set; }

    [JsonPropertyName("code")]
    public required string Code { get; set; }

    [JsonPropertyName("message")]
    public required string Message { get; set; }

    [JsonPropertyName("count")]
    public int Count { get; set; }

    [JsonPropertyName("locations")]
    public List<string> Locations { get; set; } = [];
}

public sealed class HumanValidationItem
{
    [JsonPropertyName("todoId")]
    public string? TodoId { get; set; }

    [JsonPropertyName("checkId")]
    public required string CheckId { get; set; }

    [JsonPropertyName("behavior")]
    public required string Behavior { get; set; }

    [JsonPropertyName("actions")]
    public List<string> Actions { get; set; } = [];

    [JsonPropertyName("expectedOutcome")]
    public required string ExpectedOutcome { get; set; }

    [JsonPropertyName("reason")]
    public required string Reason { get; set; }

    [JsonPropertyName("evidence")]
    public List<string> Evidence { get; set; } = [];
}
