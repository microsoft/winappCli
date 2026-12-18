// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

namespace UwpMigration.Mechanical;

public sealed record MsBuildProjectItem(
    string Kind,
    string Identity,
    string FullPath,
    string DefiningProjectFullPath,
    IReadOnlyDictionary<string, string> Metadata);

public sealed record MsBuildProjectItemEvaluation(
    bool Succeeded,
    IReadOnlyList<MsBuildProjectItem> Items,
    IReadOnlyList<string> RestoredPackageDirectories,
    string? Error)
{
    public bool DuplicatePriItemsValidated { get; init; }

    public IReadOnlyDictionary<string, string> GlobalProperties { get; init; } =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyDictionary<string, string> Properties { get; init; } =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    public static MsBuildProjectItemEvaluation Success(
        IReadOnlyList<MsBuildProjectItem> items,
        IReadOnlyList<string>? restoredPackageDirectories = null,
        bool duplicatePriItemsValidated = false) =>
        new(true, items, restoredPackageDirectories ?? [], null)
        {
            DuplicatePriItemsValidated = duplicatePriItemsValidated
        };

    public static MsBuildProjectItemEvaluation Failure(string error) =>
        new(false, [], [], error);
}

public interface IMsBuildProjectItemEvaluator
{
    Task<MsBuildProjectItemEvaluation> EvaluateAsync(
        FileInfo project,
        CancellationToken cancellationToken = default);

    Task<MsBuildProjectItemEvaluation> EvaluateAsync(
        FileInfo project,
        IReadOnlyDictionary<string, string> globalProperties,
        CancellationToken cancellationToken) =>
        globalProperties.Count == 0
            ? EvaluateAsync(project, cancellationToken)
            : Task.FromResult(MsBuildProjectItemEvaluation.Failure(
                "This evaluator does not support explicit MSBuild global properties.") with
                {
                    GlobalProperties = new Dictionary<string, string>(globalProperties, StringComparer.OrdinalIgnoreCase)
                });
}
