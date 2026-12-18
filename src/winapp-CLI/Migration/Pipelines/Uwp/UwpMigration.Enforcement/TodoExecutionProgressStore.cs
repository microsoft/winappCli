// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using UwpMigration.Contracts;
using WinAppMigration.Enforcement;

namespace UwpMigration.Enforcement;

internal static class TodoExecutionProgressStore
{
    internal static async Task<TodoExecutionContext> LoadBookkeepingAsync(
        DirectoryInfo target, CancellationToken cancellationToken)
    {
        var files = await UwpWorkspaceStore.LoadReportAsync(target, cancellationToken);
        return new(files.Report,
            await LoadProgressAsync(files.Target, cancellationToken));
    }

    internal static async Task<TodoExecutionProgressDocument> LoadProgressAsync(
        DirectoryInfo target, CancellationToken cancellationToken)
    {
        var (progress, progressError) =
            await EnforcementStore.TryLoadAsync<TodoExecutionProgressDocument>(
                target,
                EnforcementStore.TodoProgressPath,
                UwpJsonContext.Shared.TodoExecutionProgressDocument,
                cancellationToken);
        if (progressError is not null)
        {
            throw new InvalidDataException(progressError);
        }
        progress ??= new TodoExecutionProgressDocument();
        Validate(progress);
        return progress;
    }

    internal static Task SaveAsync(
        DirectoryInfo target,
        TodoExecutionProgressDocument document,
        CancellationToken cancellationToken)
    {
        document.SchemaVersion = TodoExecutionProgressDocument.CurrentSchemaVersion;
        return EnforcementStore.WriteAtomicAsync(
            target,
            EnforcementStore.TodoProgressPath,
            document,
            UwpJsonContext.Shared.TodoExecutionProgressDocument,
            cancellationToken);
    }

    internal static void Validate(
        TodoExecutionProgressDocument document)
    {
        if (document.SchemaVersion != TodoExecutionProgressDocument.CurrentSchemaVersion &&
            document.SchemaVersion != "3.0")
        {
            throw new InvalidDataException(
                $"todo-progress.json schemaVersion '{document.SchemaVersion}' is not supported.");
        }
        if (document.FirstDevelopmentStartedAt == default(DateTimeOffset) ||
            document.SchemaVersion == "3.0" && document.FirstDevelopmentStartedAt is not null)
        {
            throw new InvalidDataException("todo-progress.json contains an invalid first development start.");
        }

        if (document.Todos is null || document.Todos.Any(item => item is null ||
                item.Events is null || item.Events.Any(entry => entry is null || entry.Evidence is null)))
        {
            throw new InvalidDataException("todo-progress.json requires non-null TODOs, events, and evidence collections.");
        }

        var duplicate = document.Todos
            .GroupBy(item => item.TodoId, StringComparer.Ordinal)
            .FirstOrDefault(group =>
                string.IsNullOrWhiteSpace(group.Key) ||
                group.Count() > 1);
        if (duplicate is not null)
        {
            throw new InvalidDataException(
                "todo-progress.json TODO IDs must be non-empty and unique.");
        }
        foreach (var progress in document.Todos)
        {
            if (progress.Attempt < 0 ||
                progress.Events.Select(item => item.Sequence)
                    .Any(sequence => sequence <= 0) ||
                progress.Events.Select(item => item.Sequence)
                    .Distinct()
                    .Count() != progress.Events.Count ||
                progress.Events.Any(item =>
                    item.Kind is not (
                        TodoExecutionService.ApproachSelected or
                        TodoExecutionService.Implementation or
                        TodoExecutionService.ApproachRejected) ||
                    string.IsNullOrWhiteSpace(item.Outcome) ||
                    string.IsNullOrWhiteSpace(item.Summary) ||
                    item.RecordedAt == default ||
                    item.Kind == TodoExecutionService.Implementation &&
                        item.Outcome is not ("passed" or "failed")))
            {
                throw new InvalidDataException(
                    $"todo-progress.json contains invalid event history for TODO '{progress.TodoId}'.");
            }
        }
    }

}

internal sealed record TodoExecutionContext(
    MigrationReport Report,
    TodoExecutionProgressDocument Progress);
