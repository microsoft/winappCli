// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using UwpMigration.Mechanical;

namespace UwpMigration.Mechanical.Tests;

internal sealed class FakeProcessRunner : IProcessRunner
{
    public Func<IReadOnlyList<string>, (int ExitCode, string Output, string Error)>?
        RunDotnetCommandHandler
    { get; set; }

    public List<(string WorkingDirectory, IReadOnlyList<string> Arguments)>
        CommandCalls
    { get; } = [];

    public Task<ProcessResult> RunDotNetAsync(
        DirectoryInfo workingDirectory,
        IReadOnlyList<string> arguments,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var recorded = arguments.ToArray();
        CommandCalls.Add((workingDirectory.FullName, recorded));
        var result = RunDotnetCommandHandler?.Invoke(recorded)
            ?? throw new InvalidOperationException("The test did not configure a dotnet invocation.");
        return Task.FromResult(new ProcessResult(
            result.ExitCode,
            result.Output,
            result.Error));
    }
}
