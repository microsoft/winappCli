// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json.Nodes;
using WinAppMigration.Enforcement;

namespace UwpMigration.Enforcement;

public sealed class DevelopmentResult
{
    public string ArtifactClass { get; init; } = "diagnostic";
    public required string Operation { get; init; }
    public required string TargetRoot { get; init; }
    public required string Project { get; init; }
    public required string OutputPath { get; init; }
    public required string ErrorPath { get; init; }
    public int ExitCode { get; init; }
    public bool Success { get; set; }
    public bool InfrastructureFailure { get; init; }
    public string? Error { get; set; }
    public List<DiagnosticGroup> Diagnostics { get; init; } = [];
    public int? ProcessId { get; init; }
    public DateTimeOffset? ProcessStartedAt { get; init; }
    public DateTimeOffset CompletedAt { get; init; }
    public string? Seal { get; set; }
    public string? SealPublicKey { get; set; }
}

public sealed class UwpDevelopmentRunner(
    IEnforcementProcessRunner processRunner,
    IWindowOwnerResolver? windowOwnerResolver = null,
    TimeProvider? timeProvider = null)
{
    private const string LaunchPath = ".migration-evidence/development/launch.json";
    private readonly IWindowOwnerResolver _resolver = windowOwnerResolver ??
        processRunner as IWindowOwnerResolver ?? WindowsWindowOwnerResolver.Instance;
    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;

    public Task<DevelopmentResult> BuildAsync(DirectoryInfo target, DevelopmentOptions options,
        CancellationToken cancellationToken = default) =>
        ExecuteAsync(target, options, "build", false, cancellationToken);

    public Task<DevelopmentResult> RunAsync(DirectoryInfo target, DevelopmentOptions options,
        bool debugOutput = false, CancellationToken cancellationToken = default) =>
        ExecuteAsync(target, options, "run", debugOutput, cancellationToken);

    private async Task<DevelopmentResult> ExecuteAsync(DirectoryInfo target, DevelopmentOptions options,
        string operation, bool debugOutput, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(options);
        target = UwpWorkspaceStore.ResolveTarget(target);
        await using var operationLock = await EnforcementStore.AcquireDevelopmentLockAsync(target, token);
        UwpWorkspaceFiles files;
        string project;
        List<string> arguments;
        await using (var stateLock = await EnforcementStore.AcquireLockAsync(target, token))
        {
            files = await UwpWorkspaceStore.LoadReportAsync(target, token);
            project = UwpWorkspaceStore.ResolveTargetProject(files);
            arguments = debugOutput
                ? BuildDiagnosticArguments(project, options)
                : BuildRunArguments(project, options,
                    operation == "build" ? "--no-launch" : "--detach");
            await TodoExecutionService.BeginDevelopmentAsync(files, _time.GetUtcNow(), token);
        }
        var raw = await processRunner.RunAsync(options.WinAppExecutable, files.Target, arguments, token);
        var parsed = WinAppRunResultParser.Parse(raw.Output);
        ProcessIdentity identity = default;
        var success = raw.ExitCode == 0 && !raw.InfrastructureFailure && string.IsNullOrWhiteSpace(parsed.Error) &&
            (debugOutput || parsed.Structured);
        var error = !debugOutput && !parsed.Structured
            ? "WinApp did not return a structured development build/run result." : parsed.Error;
        if (operation == "run" && !debugOutput && success &&
            (parsed.ProcessId is not > 0 ||
             !_resolver.TryGetProcessIdentity(parsed.ProcessId.Value, out identity) ||
             identity.ProcessId != parsed.ProcessId || identity.StartedAt == DateTimeOffset.MinValue ||
             identity.StartedAt > _time.GetUtcNow()))
        {
            success = false;
            error = "Cannot establish the development launch's live PID and start time.";
        }
        var result = await SaveOutputAsync(files, project, operation, raw, token, parsed.ProcessId,
            identity.StartedAt == default ? null : identity.StartedAt);
        result.Success = success;
        result.Error = error;
        if (operation == "run" && !debugOutput)
        {
            (result.Seal, result.SealPublicKey) = DevelopmentLaunchSeal.SignDocument("development-launch", LaunchPayload(result));
            await EnforcementStore.WriteAtomicAsync(files.Target, LaunchPath, result,
                UwpJsonContext.Shared.DevelopmentResult, token);
        }
        return result;
    }

    public async Task<DevelopmentResult> InvokeUiAsync(DirectoryInfo target, string executable,
        IReadOnlyList<string> arguments, CancellationToken cancellationToken = default)
    {
        if (arguments.Count == 0)
        {
            throw new ArgumentException("A WinApp UI command is required.", nameof(arguments));
        }

        target = UwpWorkspaceStore.ResolveTarget(target);
        await using var operationLock = await EnforcementStore.AcquireDevelopmentLockAsync(target, cancellationToken);
        UwpWorkspaceFiles files;
        DevelopmentResult launch;
        ProcessIdentity identity;
        await using (var stateLock = await EnforcementStore.AcquireLockAsync(target, cancellationToken))
        {
            files = await UwpWorkspaceStore.LoadReportAsync(target, cancellationToken);
            var (record, error) = await EnforcementStore.TryLoadAsync(files.Target, LaunchPath,
                UwpJsonContext.Shared.DevelopmentResult, cancellationToken);
            if (record is null || error is not null || !record.Success ||
                record.ArtifactClass != "diagnostic" || record.Operation != "run" ||
                record.TargetRoot != files.Target.FullName || record.Project != UwpWorkspaceStore.ResolveTargetProject(files) ||
                record.ProcessId is not > 0 || record.ProcessStartedAt is null)
            {
                throw new InvalidDataException(error ?? "Run uwp dev run before development UI automation.");
            }

            launch = record;
            identity = new(record.ProcessId.Value, record.ProcessStartedAt.Value);
        }
        if (!DevelopmentLaunchSeal.VerifyDocument("development-launch",
                LaunchPayload(launch), launch.Seal, launch.SealPublicKey))
        {
            throw new InvalidDataException("The development launch record is not authentic.");
        }

        if (!_resolver.TryGetProcessIdentity(identity.ProcessId, out var live) || live != identity)
        {
            throw new InvalidDataException("The development process exited or its PID was reused.");
        }

        if (WinAppUiArguments.SingleOption(arguments, "-a", "--app") is not null ||
            WinAppUiArguments.SingleOption(arguments, "--pid", "--process-id") is not null)
        {
            throw new InvalidDataException("Development UI commands must address a window owned by the recorded launch.");
        }

        WindowBindingEvidence? binding = null;
        long? window = null;
        if (arguments[0] != "list-windows")
        {
            window = ReplayWindowBinding.RequireWindow(arguments);
            binding = WindowBindingResolver.ResolveForReplay(_resolver, window.Value, identity);
        }
        var output = WinAppUiArguments.SingleOption(arguments, "-o", "--output");
        if (arguments[0] == "screenshot" && output is null)
        {
            throw new InvalidDataException("Specify a target-contained --output for an explicit screenshot.");
        }

        if (output is not null)
        {
            var relative = Path.IsPathRooted(output) ? Path.GetRelativePath(files.Target.FullName, output) : output;
            if (!EnforcementStore.TryResolveContainedPath(files.Target, relative, out _, out var outputError))
            {
                throw new InvalidDataException(outputError);
            }
        }
        var command = WinAppUiArguments.WithDefaultInspectDepth(arguments);
        var raw = await processRunner.RunAsync(executable, files.Target, ["ui", .. command], cancellationToken);
        if (_resolver.TryGetProcessIdentity(identity.ProcessId, out live) && live != identity)
        {
            throw new InvalidDataException("The development process identity changed during the UI operation.");
        }

        if (window is not null && binding is not null &&
            _resolver.TryGetOwnerIdentity(window.Value, out _) &&
            !WindowBindingResolver.MatchesLiveBinding(_resolver, window.Value, identity, binding))
        {
            throw new InvalidDataException("The development window changed ownership during the UI operation.");
        }

        return await SaveOutputAsync(files, launch.Project, "ui", raw, cancellationToken);
    }

    private static string LaunchPayload(DevelopmentResult launch)
    {
        var payload = new JsonObject
        {
            [nameof(launch.ArtifactClass)] = launch.ArtifactClass,
            [nameof(launch.Operation)] = launch.Operation,
            [nameof(launch.TargetRoot)] = launch.TargetRoot,
            [nameof(launch.Project)] = launch.Project,
            [nameof(launch.Success)] = launch.Success
        };
        if (launch.ProcessId is { } processId)
        {
            payload[nameof(launch.ProcessId)] = processId;
        }

        if (launch.ProcessStartedAt is { } startedAt)
        {
            payload[nameof(launch.ProcessStartedAt)] = JsonValue.Create(startedAt);
        }

        payload[nameof(launch.CompletedAt)] = JsonValue.Create(launch.CompletedAt);
        return payload.ToJsonString(EnforcementStore.JsonOptions);
    }

    private static List<string> BuildRunArguments(string project, DevelopmentOptions options, string mode)
    {
        var arguments = new List<string> { "run", project, mode, "--json" };
        AddBuildSelectionArguments(arguments, options);
        return arguments;
    }

    private static List<string> BuildDiagnosticArguments(string project, DevelopmentOptions options)
    {
        var arguments = new List<string> { "run", project, "--debug-output" };
        AddBuildSelectionArguments(arguments, options);
        return arguments;
    }

    private static void AddBuildSelectionArguments(List<string> arguments, DevelopmentOptions options)
    {
        if (!string.IsNullOrWhiteSpace(options.Configuration))
        {
            arguments.AddRange(["--configuration", options.Configuration]);
        }

        if (!string.IsNullOrWhiteSpace(options.Architecture))
        {
            arguments.AddRange(["--arch", options.Architecture]);
        }

        if (!string.IsNullOrWhiteSpace(options.Runtime))
        {
            arguments.AddRange(["--runtime", options.Runtime]);
        }

        if (!string.IsNullOrWhiteSpace(options.Framework))
        {
            arguments.AddRange(["--framework", options.Framework]);
        }

        foreach (var property in options.Properties)
        {
            if (string.IsNullOrWhiteSpace(property) || !property.Contains('='))
            {
                throw new ArgumentException("Each WinApp CLI property must use Name=Value syntax.", nameof(options));
            }

            arguments.AddRange(["--property", property]);
        }
    }

    private async Task<DevelopmentResult> SaveOutputAsync(UwpWorkspaceFiles files, string project, string operation,
        EnforcementProcessResult raw, CancellationToken token, int? processId = null, DateTimeOffset? processStart = null)
    {
        var directory = $".migration-evidence/development/{operation}-{Guid.NewGuid():N}";
        var output = $"{directory}/stdout.log";
        var error = $"{directory}/stderr.log";
        await EnforcementStore.WriteTextAtomicAsync(files.Target, output, raw.Output, token);
        await EnforcementStore.WriteTextAtomicAsync(files.Target, error, raw.Error, token);
        return new()
        {
            Operation = operation,
            TargetRoot = files.Target.FullName,
            Project = project,
            OutputPath = output,
            ErrorPath = error,
            ExitCode = raw.ExitCode,
            Success = raw.ExitCode == 0 && !raw.InfrastructureFailure,
            InfrastructureFailure = raw.InfrastructureFailure,
            Diagnostics = DiagnosticGrouper.Group($"{raw.Error}{Environment.NewLine}{raw.Output}"),
            ProcessId = processId,
            ProcessStartedAt = processStart,
            CompletedAt = _time.GetUtcNow()
        };
    }
}
