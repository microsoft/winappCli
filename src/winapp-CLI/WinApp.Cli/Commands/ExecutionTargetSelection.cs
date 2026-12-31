// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.CommandLine;
using System.CommandLine.Parsing;
using WinApp.Cli.ExecutionTargets.Abstractions;
using WinApp.Cli.ExecutionTargets.WindowsSandbox;

namespace WinApp.Cli.Commands;

/// <summary>
/// Marks a command tree that can run somewhere other than this machine.
/// </summary>
/// <remarks>
/// Implemented by the root of each target-aware tree (<c>run</c>, <c>unregister</c>, <c>ui</c>).
/// Descendants inherit it by being reached through that root, so a new <c>ui</c> verb is target-aware
/// automatically instead of having to remember a flag.
/// </remarks>
internal interface ITargetAwareCommand;

/// <summary>
/// The shared <c>--on</c> selector, and the fail-closed rules that make it safe.
/// </summary>
/// <remarks>
/// <para>
/// <c>--on</c> is declared twice under the same name. <see cref="OnOption"/> is the visible one,
/// attached to each target-aware command, so help, completion, and the CLI schema show it only
/// where it works. <see cref="UnsupportedOnOption"/> is a hidden, recursive copy on the root, and
/// it matters for safety rather than convenience: System.CommandLine binds an unrecognised token to
/// a nearby optional positional argument rather than failing, so a command that did not parse
/// <c>--on</c> would happily swallow <c>--on sandbox</c> into its <c>selector</c> argument and then
/// run the command on this desktop, reporting success. The hidden copy makes every command parse
/// the token so it can be rejected where it is meaningless: a command either honours <c>--on</c>
/// or says it cannot. A command's own options take precedence over a parent's recursive ones, so
/// on a target-aware command the token binds to <see cref="OnOption"/>.
/// </para>
/// <para>
/// There is deliberately no short alias. <c>-o</c> is already <c>--output</c>, and <c>--target</c>
/// already means the UI element a verb acts on.
/// </para>
/// </remarks>
internal static class ExecutionTargetSelection
{
    internal static bool IsCommandInvocation(ParseResult parseResult) =>
        parseResult.Errors.Count == 0 &&
        parseResult.CommandResult.Command.Action is { } action &&
        ReferenceEquals(parseResult.Action, action);

    private const string OnOptionDescription =
        "Run this command on the named execution target instead of this machine. " +
        "Supported: 'sandbox' (the Windows Sandbox winapp manages), 'hyperv:<name-or-guid>' " +
        "(a Hyper-V VM running 'winapp target serve'), and 'local' (the default). " +
        "There is no fallback: if the target cannot be prepared, the command fails rather than " +
        "running here.";

    /// <summary>
    /// Selects where a target-aware command runs. Attached to each <see cref="ITargetAwareCommand"/>
    /// root; recursive so every verb beneath one (each <c>ui</c> verb) accepts it too.
    /// </summary>
    public static Option<string?> OnOption { get; } = new("--on")
    {
        Description = OnOptionDescription,
        Recursive = true,
    };

    /// <summary>
    /// Hidden, recursive copy of <c>--on</c> on the root, so commands that cannot honour it still
    /// parse it and reject it instead of absorbing it into a positional argument. Also catches
    /// <c>--on</c> written before the subcommand (<c>winapp --on sandbox run</c>).
    /// </summary>
    public static Option<string?> UnsupportedOnOption { get; } = new("--on")
    {
        Description = OnOptionDescription,
        Recursive = true,
        Hidden = true,
    };

    /// <summary>Whether <paramref name="option"/> is either declaration of <c>--on</c>.</summary>
    public static bool IsSelectorOption(Option option) =>
        option == OnOption || option == UnsupportedOnOption;

    /// <summary>
    /// Requires a specific Windows Sandbox. Attached to each <see cref="ITargetAwareCommand"/> root
    /// and to <c>winapp target</c>; it overrides <c>WINAPP_EXPECT_SANDBOX</c>.
    /// </summary>
    public static Option<string?> ExpectSandboxOption { get; } = new(SandboxExpectation.OptionName)
    {
        Description =
            "Use only this Windows Sandbox: its provider GUID from 'wsb list'. " +
            "winapp fails instead of starting or taking over any other Sandbox. " +
            "Overrides the WINAPP_EXPECT_SANDBOX environment variable.",
        Recursive = true,
    };

    /// <summary>The selector as typed, or null when <c>--on</c> was not supplied.</summary>
    public static string? RawSelector(ParseResult parseResult)
    {
        ArgumentNullException.ThrowIfNull(parseResult);

        if (SuppliedResult(parseResult) is not { } result)
        {
            return null;
        }

        try
        {
            return result.GetValueOrDefault<string?>();
        }
        catch (InvalidOperationException)
        {
            // The option was written without its value. System.CommandLine records that as a parse
            // error and refuses to bind, and its own error path reports it; treating it as "not
            // supplied" here keeps this method total rather than making every caller guard.
            return null;
        }
    }

    /// <summary>Whether the user supplied <c>--on</c> at all.</summary>
    public static bool WasSupplied(ParseResult parseResult) => SuppliedResult(parseResult) is not null;

    private static OptionResult? SuppliedResult(ParseResult parseResult) =>
        parseResult.GetResult(OnOption) is { Implicit: false } onResult
            ? onResult
            : parseResult.GetResult(UnsupportedOnOption) is { Implicit: false } unsupportedResult
                ? unsupportedResult
                : null;

    private static bool WasSuppliedTwice(ParseResult parseResult) =>
        parseResult.GetResult(OnOption) is { Implicit: false } &&
        parseResult.GetResult(UnsupportedOnOption) is { Implicit: false };

    /// <summary>Whether the selected command can run anywhere but this machine.</summary>
    public static bool IsTargetAware(ParseResult parseResult)
    {
        ArgumentNullException.ThrowIfNull(parseResult);

        if (parseResult.CommandResult.Command is DevToolsCommentsListCommand or DevToolsCommentsGetCommand ||
            parseResult.CommandResult.Command is DevToolsCommentsUpdateCommand &&
                string.IsNullOrWhiteSpace(parseResult.GetValue(DevToolsCommentsUpdateCommand.AppOption)) ||
            parseResult.CommandResult.Command is DevToolsCommentsDeleteCommand &&
                string.IsNullOrWhiteSpace(parseResult.GetValue(DevToolsCommentsDeleteCommand.AppOption)))
        {
            return false;
        }

        for (Command? command = parseResult.CommandResult.Command; command is not null;
             command = command.Parents.OfType<Command>().FirstOrDefault())
        {
            if (command is ITargetAwareCommand)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Resolves the target this invocation runs on, defaulting to this machine.
    /// </summary>
    /// <remarks>
    /// Only ever called after <see cref="Validate"/> has accepted the command line, so an invalid
    /// selector can never reach a handler and fall back to local execution.
    /// </remarks>
    /// <exception cref="ExecutionTargetException">The selector does not name a usable target.</exception>
    public static ExecutionTargetRef Resolve(ParseResult parseResult)
    {
        var selector = RawSelector(parseResult);

        return selector is null
            ? ExecutionTargetRef.Local
            : ExecutionTargetSelector.Parse(selector);
    }

    /// <summary>
    /// Checks everything about target selection that must fail before dispatch.
    /// </summary>
    /// <remarks>
    /// Returns the failure rather than throwing so the caller can render it in whichever shape the
    /// invoked command promises.
    /// </remarks>
    /// <returns>The failure, or null when the command line is acceptable.</returns>
    public static ExecutionTargetErrorInfo? Validate(ParseResult parseResult)
    {
        ArgumentNullException.ThrowIfNull(parseResult);

        // A command line the parser already rejected — `--on` with no value, for example — is
        // reported by System.CommandLine's own error path, which does not dispatch. Reading a value
        // out of a result that failed to bind would only turn a clear parse error into an opaque
        // one.
        if (parseResult.Errors.Count > 0)
        {
            return null;
        }

        if (!WasSupplied(parseResult))
        {
            return ValidateExpectation(parseResult);
        }

        if (!IsTargetAware(parseResult))
        {
            // Explicitly refused rather than ignored. Silently dropping it would run the command
            // here after the user asked for somewhere else, which is the one outcome '--on' exists
            // to prevent.
            var name = DescribeCommand(parseResult);
            if (parseResult.CommandResult.Command is DevToolsCommentsListCommand or DevToolsCommentsGetCommand or
                DevToolsCommentsUpdateCommand or DevToolsCommentsDeleteCommand)
            {
                return ExecutionTargetException.Create(
                    ExecutionTargetErrorCodes.TargetInvalid,
                    $"'{name}' uses locally saved comments; --on is only meaningful when a mutation includes --app to refresh live markers.",
                    userAction: "Remove --on and choose the host project with --source-root.",
                    context: new Dictionary<string, string> { ["command"] = name }).Error;
            }

            return ExecutionTargetException.Create(
                ExecutionTargetErrorCodes.TargetInvalid,
                $"'winapp {name}' always runs on this machine, so it does not accept --on.",
                userAction:
                    "Remove --on. To run an app somewhere else, use 'winapp run', 'winapp ui', or " +
                    "'winapp unregister'; to run an arbitrary command there, use 'winapp target exec'.",
                example: "winapp run . --on sandbox",
                context: new Dictionary<string, string> { ["command"] = name }).Error;
        }

        if (WasSuppliedTwice(parseResult))
        {
            return ExecutionTargetException.Create(
                ExecutionTargetErrorCodes.TargetInvalid,
                "--on was given more than once.",
                userAction: "Pass --on once, after the command name.",
                example: "winapp run . --on sandbox").Error;
        }

        return ExecutionTargetSelector.TryParse(RawSelector(parseResult), out _, out var error)
            ? ValidateExpectation(parseResult)
            : error;
    }

    /// <summary>The value of <c>--expect-sandbox</c>, or null when it was not supplied.</summary>
    public static string? RawExpectation(ParseResult parseResult)
    {
        ArgumentNullException.ThrowIfNull(parseResult);

        return parseResult.GetResult(ExpectSandboxOption) is { Implicit: false }
            ? parseResult.GetValue(ExpectSandboxOption)
            : null;
    }

    /// <summary>Whether this invocation routes to Sandbox through a selector or the target namespace.</summary>
    public static bool TargetsSandbox(ParseResult parseResult)
    {
        for (Command? command = parseResult.CommandResult.Command; command is not null;
             command = command.Parents.OfType<Command>().FirstOrDefault())
        {
            if (command is TargetCommand)
            {
                // Inspect the target verb's selector argument (if any) so --expect-sandbox only
                // applies when the target command actually targets Windows Sandbox, not hyperv:.
                var selectorArg = parseResult.CommandResult.Command.Arguments
                    .OfType<Argument<string>>()
                    .FirstOrDefault(arg => string.Equals(arg.Name, "target", StringComparison.Ordinal));
                if (selectorArg is null)
                {
                    return false;
                }

                string? raw;
                try
                {
                    raw = parseResult.GetValue(selectorArg);
                }
                catch (InvalidOperationException)
                {
                    return false;
                }

                return ExecutionTargetSelector.TryParse(raw, out var parsed, out _) &&
                    parsed!.Kind == ExecutionTargetRef.SandboxKind;
            }
        }

        return IsTargetAware(parseResult) && Resolve(parseResult).Kind == ExecutionTargetRef.SandboxKind;
    }

    /// <summary>
    /// <c>--expect-sandbox</c> constrains which Sandbox is used, so it is only meaningful where a
    /// Sandbox is the target. Accepting it with <c>--on local</c> would look like a safety check
    /// that never runs.
    /// </summary>
    private static ExecutionTargetErrorInfo? ValidateExpectation(ParseResult parseResult)
    {
        if (RawExpectation(parseResult) is not { } raw)
        {
            return null;
        }

        try
        {
            SandboxExpectation.Parse(raw, SandboxExpectation.OptionName);
        }
        catch (ExecutionTargetException ex)
        {
            return ex.Error;
        }

        return TargetsSandbox(parseResult)
            ? null
            : ExecutionTargetException.Create(
                ExecutionTargetErrorCodes.TargetInvalid,
                $"{SandboxExpectation.OptionName} only applies to commands targeting Windows Sandbox.",
                userAction: $"Use a command that supports --on sandbox, or remove {SandboxExpectation.OptionName}.",
                example: $"winapp run . --on sandbox {SandboxExpectation.OptionName} <sandbox-id>").Error;
    }

    /// <summary>The invoked command's path under <c>winapp</c>, for an error message.</summary>
    private static string DescribeCommand(ParseResult parseResult)
    {
        var names = new List<string>();

        for (Command? command = parseResult.CommandResult.Command; command is not null;
             command = command.Parents.OfType<Command>().FirstOrDefault())
        {
            if (command is RootCommand)
            {
                break;
            }

            names.Insert(0, command.Name);
        }

        return names.Count == 0 ? "(root)" : string.Join(' ', names);
    }
}
