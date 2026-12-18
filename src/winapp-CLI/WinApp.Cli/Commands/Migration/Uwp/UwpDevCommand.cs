// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.CommandLine;
using System.Text.Json.Nodes;
using UwpMigration.Enforcement;
using WinAppMigration.Enforcement;

namespace WinAppMigration.Cli.Pipelines.Uwp;

internal sealed class UwpDevCommand : Command
{
    internal UwpDevCommand(IEnforcementProcessRunner processRunner, string? defaultWinAppExecutable = null) :
        base("dev", "Build, run and debug after the first TODO implementation pass, without acceptance verdicts.")
    {
        foreach (var operation in new[] { "build", "run", "ui" })
        {
            Subcommands.Add(CreateCommand(operation, processRunner, defaultWinAppExecutable));
        }
    }

    private static Command CreateCommand(
        string operation, IEnforcementProcessRunner processRunner, string? defaultWinAppExecutable)
    {
        var command = new Command(operation, $"Development {operation}; output is diagnostic, never canonical acceptance.");
        var target = new Argument<DirectoryInfo>("target");
        target.AcceptExistingOnly();
        var executable = new Option<string?>("--winapp");
        var configuration = new Option<string?>("--configuration");
        var architecture = new Option<string?>("--architecture");
        var runtime = new Option<string?>("--runtime");
        var framework = new Option<string?>("--framework");
        var properties = new Option<string[]>("--property") { AllowMultipleArgumentsPerToken = false };
        var debug = new Option<bool>("--debug-output");
        var raw = new Option<bool>("--raw-output")
        {
            Description = "Print the saved stdout/stderr unchanged instead of the diagnostic summary."
        };
        var arguments = new Argument<string[]>("arguments") { Arity = ArgumentArity.OneOrMore };
        command.Arguments.Add(target);
        command.Options.Add(executable);
        command.Options.Add(raw);
        if (operation == "ui")
        {
            command.Arguments.Add(arguments);
        }
        else
        {
            command.Options.Add(configuration);
            command.Options.Add(architecture);
            command.Options.Add(runtime);
            command.Options.Add(framework);
            command.Options.Add(properties);
            if (operation == "run")
            {
                command.Options.Add(debug);
            }
        }
        command.SetAction(async (result, token) =>
        {
            try
            {
                var runner = new UwpDevelopmentRunner(processRunner);
                var winApp = result.GetValue(executable) ??
                    Environment.GetEnvironmentVariable("WINAPP_MIGRATE_WINAPP_PATH") ?? defaultWinAppExecutable ?? "winapp";
                DevelopmentResult receipt;
                if (operation == "ui")
                {
                    receipt = await runner.InvokeUiAsync(result.GetValue(target)!, winApp,
                        result.GetValue(arguments) ?? [], token);
                }
                else
                {
                    var options = new DevelopmentOptions
                    {
                        WinAppExecutable = winApp,
                        Configuration = result.GetValue(configuration),
                        Architecture = result.GetValue(architecture),
                        Runtime = result.GetValue(runtime),
                        Framework = result.GetValue(framework),
                        Properties = result.GetValue(properties) ?? []
                    };
                    receipt = operation == "build"
                        ? await runner.BuildAsync(result.GetValue(target)!, options, token)
                        : await runner.RunAsync(result.GetValue(target)!, options, result.GetValue(debug), token);
                }
                if (result.GetValue(raw))
                {
                    var root = new DirectoryInfo(receipt.TargetRoot);
                    Console.Out.Write(await File.ReadAllTextAsync(Path.Combine(root.FullName, receipt.OutputPath), token));
                    Console.Error.Write(await File.ReadAllTextAsync(Path.Combine(root.FullName, receipt.ErrorPath), token));
                }
                else
                {
                    Console.Out.WriteLine(await UwpDevOutput.SummarizeAsync(receipt, token));
                }

                return receipt.Success ? 0 : receipt.ExitCode == 0 ? 1 : receipt.ExitCode;
            }
            catch (Exception exception) when (exception is ArgumentException or InvalidDataException or IOException or
                UnauthorizedAccessException or EnforcementLockTimeoutException)
            {
                Console.Out.WriteLine(new JsonObject
                {
                    ["status"] = "error",
                    ["error"] = exception.Message
                }.ToJsonString(EnforcementStore.JsonOptions));
                return 1;
            }
        });
        return command;
    }
}
