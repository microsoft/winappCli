// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.CommandLine;
using System.CommandLine.Parsing;
using UwpMigration.Mechanical;
using WinApp.Cli.Helpers;
using WinAppMigration.Cli.Pipelines.Uwp;
using WinAppMigration.Enforcement;

namespace WinApp.Cli.Commands;

internal sealed class MigrationCommand : Command, IShortDescription
{
    public string ShortDescription => "Migrate a C# UWP application to WinUI 3";

    public MigrationCommand(
        MechanicalMigration.Engine engine,
        IMsBuildProjectItemEvaluator evaluator,
        IEnforcementProcessRunner processRunner)
        : base("migrate", "Migrate applications to WinUI 3 and the Windows App SDK.")
    {
        Subcommands.Add(new UwpCommand(engine, evaluator, processRunner, Environment.ProcessPath));
    }

    internal static bool IsDescendant(ParseResult result)
    {
        for (var command = result.CommandResult; command is not null; command = command.Parent as CommandResult)
        {
            if (command.Command is MigrationCommand)
            {
                return true;
            }
        }
        return false;
    }

    internal static bool IsStructuredOutput(ParseResult result)
    {
        for (var command = result.CommandResult; command is not null; command = command.Parent as CommandResult)
        {
            if (command.Command is UwpTodoCommand)
            {
                return true;
            }
            if (command.Command is UwpDevCommand)
            {
                var raw = result.CommandResult.Command.Options
                    .OfType<Option<bool>>().SingleOrDefault(option => option.Name == "--raw-output");
                return raw is null || !result.GetValue(raw);
            }
        }
        return false;
    }
}
