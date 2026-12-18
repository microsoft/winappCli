// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using UwpMigration.Contracts;
using UwpMigration.Mechanical;
using WinAppMigration.Enforcement;

namespace UwpMigration.Enforcement;

public static class TodoExecutionService
{
    public const string FirstPassImplementation =
        "Complete and record the first implementation pass for every migration TODO before the first uwp dev build/run. Parallelize disjoint source changes and integrate them first; do not mark unfinished work implemented.";

    public const string ImplementationReview =
        "Review source-preserving implementation with uwp dev build/run/ui and hand off unverified behavior. Implementation bookkeeping does not establish application equivalence.";

    public static async Task<IReadOnlyList<string>> RelatedTodoIdsAsync(
        DirectoryInfo target, IEnumerable<DiagnosticGroup> diagnostics, CancellationToken cancellationToken = default)
    {
        var files = await UwpWorkspaceStore.LoadReportAsync(target, cancellationToken);
        var locations = diagnostics.SelectMany(item => item.Locations).Select(Normalize)
            .Where(path => path is not null).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return files.Report.Todos.Where(todo =>
            todo.Locations.Select(location => location.Path).Concat(todo.TouchSet?.Paths ?? [])
                .Select(Normalize).Any(path => path is not null && locations.Contains(path)))
            .Select(todo => todo.Id).ToArray();

        string? Normalize(string path)
        {
            var colon = path.LastIndexOf(':');
            if (colon >= 0 && int.TryParse(path[(colon + 1)..], out _))
            {
                path = path[..colon];
            }

            var relative = Path.IsPathRooted(path) ? Path.GetRelativePath(files.Target.FullName, path) : path;
            return EnforcementStore.TryResolveContainedPath(files.Target, relative, out var full, out _)
                ? full : null;
        }
    }

    public const string ApproachSelected = "approach-selected";
    public const string Implementation = "implementation";
    public const string ApproachRejected = "approach-rejected";

    private static readonly HashSet<string> TerminalStatuses =
        new(StringComparer.OrdinalIgnoreCase)
        {
            "accepted", "closed", "complete", "completed",
            "done", "resolved", "verified"
        };

    public static async Task<TodoStatusSummary> StatusAsync(
        DirectoryInfo target, CancellationToken cancellationToken = default)
    {
        target = UwpWorkspaceStore.ResolveTarget(target);
        await using var operationLock = await EnforcementStore.AcquireLockAsync(target, cancellationToken);
        var context = await TodoExecutionProgressStore.LoadBookkeepingAsync(target, cancellationToken);
        var assessments = context.Report.Todos.Select(todo => ImplementationAssessment(context, todo)).ToArray();
        return TodoStatusService.Build(assessments, context.Progress);
    }

    public static async Task<TodoExecutionAssessment> ShowAsync(
        DirectoryInfo target, string todoId, CancellationToken cancellationToken = default)
    {
        RequireText(todoId, nameof(todoId));
        target = UwpWorkspaceStore.ResolveTarget(target);
        await using var operationLock = await EnforcementStore.AcquireLockAsync(target, cancellationToken);
        var context = await TodoExecutionProgressStore.LoadBookkeepingAsync(target, cancellationToken);
        return ImplementationAssessment(context, FindTodo(context.Report, todoId));
    }

    internal static async Task BeginDevelopmentAsync(
        UwpWorkspaceFiles files, DateTimeOffset startedAt, CancellationToken cancellationToken)
    {
        var progress = await TodoExecutionProgressStore.LoadProgressAsync(files.Target, cancellationToken);
        if (progress.FirstDevelopmentStartedAt is not null)
        {
            return;
        }

        var pending = files.Report.Todos.Where(todo =>
                !IsImplemented(todo, progress.Todos.SingleOrDefault(item => item.TodoId == todo.Id)))
            .Select(todo => todo.Id).ToArray();
        if (pending.Length > 0)
        {
            throw new InvalidDataException($"{FirstPassImplementation} Pending TODOs: {string.Join(", ", pending)}.");
        }

        progress.FirstDevelopmentStartedAt = startedAt;
        await TodoExecutionProgressStore.SaveAsync(files.Target, progress, cancellationToken);
    }

    public static async Task<TodoExecutionAssessment> RecordImplementationAsync(
        DirectoryInfo target,
        string todoId,
        string outcome,
        string summary,
        string? failureSignature = null,
        string? retryCondition = null,
        IReadOnlyList<string>? evidence = null,
        CancellationToken cancellationToken = default)
    {
        RequireText(todoId, nameof(todoId));
        RequireText(summary, nameof(summary));
        if (outcome is not ("implemented" or "failed"))
        {
            throw new InvalidDataException("TODO implementation outcome must be 'implemented' or 'failed'.");
        }

        var normalizedEvidence = NormalizeValues(evidence ?? []);
        await using var enforcementLock =
            await EnforcementStore.AcquireLockAsync(target, cancellationToken);
        var context = await TodoExecutionProgressStore.LoadBookkeepingAsync(target, cancellationToken);
        var todo = FindTodo(context.Report, todoId);
        var progress = FindOrCreateProgress(context.Progress, todoId);
        progress.Attempt++;
        AddEvent(progress, Implementation,
            outcome == "implemented" ? "passed" : "failed", summary,
            failureSignature, retryCondition, normalizedEvidence);
        await TodoExecutionProgressStore.SaveAsync(target, context.Progress, cancellationToken);
        return ImplementationAssessment(context, todo);
    }

    private static TodoExecutionAssessment ImplementationAssessment(TodoExecutionContext context, MigrationTodo todo)
    {
        var progress = context.Progress.Todos.SingleOrDefault(item => item.TodoId == todo.Id);
        var implemented = IsImplemented(todo, progress);
        var firstPass = context.Progress.FirstDevelopmentStartedAt is null;
        return new()
        {
            Todo = todo,
            ImplementationStatus = implemented ? "implemented" : "pending",
            VerificationStatus = "not-assessed",
            VerificationScope = "implementation-bookkeeping",
            Attempt = progress?.Attempt ?? 0,
            History = progress?.Events.Where(item => item.Kind is Implementation or ApproachRejected)
                .OrderBy(item => item.Sequence).ToList() ?? [],
            HumanValidationItems = OutOfScopeHandoffs(todo),
            NextOperation = implemented ? "review-implementation" : "record-implementation",
            NextCommand = implemented
                ? firstPass && context.Report.Todos.Any(item =>
                    !IsImplemented(item, context.Progress.Todos.SingleOrDefault(entry => entry.TodoId == item.Id)))
                    ? FirstPassImplementation : ImplementationReview
                : $"Implement TODO '{todo.Id}' and record its implementation result; " +
                    (firstPass ? FirstPassImplementation : "use uwp dev for build/run/UI debugging.")
        };
    }

    private static bool IsImplemented(MigrationTodo todo, TodoExecutionProgress? progress)
    {
        var latest = progress?.Events.Where(item => item.Kind is Implementation or ApproachRejected)
            .MaxBy(item => item.Sequence);
        return latest is not null
            ? latest.Kind == Implementation && latest.Outcome == "passed"
            : TerminalStatuses.Contains(todo.Status);
    }

    public static async Task<MigrationTodo> DiscoverAsync(
        DirectoryInfo target,
        string todoId,
        string category,
        string priority,
        string summary,
        string reason,
        string phase,
        string signature,
        IReadOnlyList<string>? evidence = null,
        IReadOnlyList<string>? locations = null,
        IReadOnlyList<string>? affectedStates = null,
        IReadOnlyList<string>? affectedFeatures = null,
        IReadOnlyList<string>? touchPaths = null,
        IReadOnlyList<string>? conflictKeys = null,
        CancellationToken cancellationToken = default)
    {
        RequireText(todoId, nameof(todoId));
        RequireText(category, nameof(category));
        RequireText(summary, nameof(summary));
        RequireText(reason, nameof(reason));
        RequireText(phase, nameof(phase));
        RequireText(signature, nameof(signature));
        if (priority is not ("required" or "recommended" or "optional"))
        {
            throw new InvalidDataException("Discovered TODO priority must be required, recommended, or optional.");
        }

        var normalizedEvidence = NormalizeValues(evidence ?? []);
        if (normalizedEvidence.Count == 0)
        {
            throw new InvalidDataException("A discovered TODO requires at least one evidence path.");
        }

        target = UwpWorkspaceStore.ResolveTarget(target);
        await using var enforcementLock =
            await EnforcementStore.AcquireLockAsync(target, cancellationToken);
        var reportPath = Path.Combine(target.FullName, "migration-report.json");
        await using var reportLock =
            await MigrationReportStore.AcquireTransactionLockAsync(reportPath, cancellationToken);
        var report = await MigrationReportStore.LoadAsync(reportPath, cancellationToken);
        if (report.Todos.Any(todo => todo.Id == todoId))
        {
            throw new InvalidDataException($"migration-report.json already contains TODO '{todoId}'.");
        }

        var todo = new MigrationTodo
        {
            Id = todoId,
            Category = category,
            Priority = priority,
            Origin = "discovered",
            Summary = summary,
            Reason = reason,
            Locations = NormalizeValues(locations ?? []).Select(path => new MigrationLocation { Path = path }).ToList(),
            AffectedStates = NormalizeValues(affectedStates ?? []),
            AffectedFeatures = NormalizeValues(affectedFeatures ?? []),
            TouchSet = new MigrationTodoTouchSet
            {
                Paths = NormalizeValues(touchPaths ?? []),
                ConflictKeys = NormalizeValues(conflictKeys ?? [])
            },
            Discovery = new MigrationTodoDiscovery
            {
                Phase = phase,
                Signature = signature,
                Evidence = normalizedEvidence
            }
        };
        report.Todos.Add(todo);
        report.Summary.TodoCategories = report.Todos.Count;
        MigrationReportPreparation.Prepare(report);
        await MigrationReportStore.WriteAtomicAsync(reportPath, report, cancellationToken);
        return todo;
    }

    internal static List<HumanValidationItem> OutOfScopeHandoffs(MigrationTodo todo)
    {
        var checks = todo.Guidance?.CompletionChecks ?? [];
        return checks.Where(check => !TodoCompletionContract.IsMechanicalCheck(check))
            .Select(check => new HumanValidationItem
            {
                TodoId = todo.Id,
                CheckId = check.Id,
                Behavior = check.VerificationKind == "implementation-review"
                    ? todo.Summary : check.Summary,
                Actions = todo.Guidance?.Classification?.DiscriminatingTests ?? [],
                ExpectedOutcome = check.VerificationKind == "implementation-review"
                    && todo.Guidance?.CompletionConditions is { Count: > 0 } conditions
                    ? string.Join(" ", conditions)
                    : check.Expected,
                Reason = "Implementation bookkeeping does not verify this behavior; review it separately."
            }).ToList();
    }

    private static MigrationTodo FindTodo(MigrationReport report, string todoId) =>
        report.Todos.SingleOrDefault(todo => todo.Id == todoId) ??
        throw new InvalidDataException($"migration-report.json does not contain TODO '{todoId}'.");

    private static TodoExecutionProgress FindOrCreateProgress(
        TodoExecutionProgressDocument document, string todoId)
    {
        var progress = document.Todos.SingleOrDefault(item => item.TodoId == todoId);
        if (progress is not null)
        {
            return progress;
        }

        progress = new TodoExecutionProgress { TodoId = todoId };
        document.Todos.Add(progress);
        return progress;
    }

    private static void AddEvent(
        TodoExecutionProgress progress, string kind, string outcome, string summary,
        string? failureSignature = null,
        string? retryCondition = null, IReadOnlyList<string>? evidence = null) =>
        progress.Events.Add(new TodoExecutionEvent
        {
            Sequence = progress.Events.Count == 0 ? 1 : progress.Events.Max(item => item.Sequence) + 1,
            Attempt = progress.Attempt,
            Kind = kind,
            Outcome = outcome,
            Summary = summary,
            FailureSignature = failureSignature,
            RetryCondition = retryCondition,
            Evidence = NormalizeValues(evidence ?? []),
            RecordedAt = DateTimeOffset.UtcNow
        });

    private static List<string> NormalizeValues(IEnumerable<string> values) =>
        values.Where(value => !string.IsNullOrWhiteSpace(value))
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();

    private static void RequireText(string value, string name)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException($"{name} cannot be null, empty, or whitespace.", name);
        }
    }

}
