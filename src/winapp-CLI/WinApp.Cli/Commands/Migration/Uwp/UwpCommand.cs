// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.CommandLine;
using UwpMigration.Mechanical;
using WinAppMigration.Enforcement;

namespace WinAppMigration.Cli.Pipelines.Uwp;

internal sealed class UwpCommand : Command
{
    public UwpCommand(
        MechanicalMigration.Engine engine,
        IMsBuildProjectItemEvaluator msBuildProjectItemEvaluator,
        IEnforcementProcessRunner enforcementProcessRunner,
        string? defaultWinAppExecutable = null)
        : base("uwp", "Migrate a C# UWP application to WinUI 3 with mechanical conversion, TODO repair and development tools.")
    {
        Subcommands.Add(new MigrateCommand(engine));
        Subcommands.Add(new MigrateVerifyCommand(msBuildProjectItemEvaluator));
        Subcommands.Add(
            new MigrateProjectItemDecisionCommand(msBuildProjectItemEvaluator));
        Subcommands.Add(new UwpDevCommand(enforcementProcessRunner, defaultWinAppExecutable));
        Subcommands.Add(new UwpTodoCommand());
    }
}
