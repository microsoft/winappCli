// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.CommandLine;
using System.CommandLine.Help;
using System.CommandLine.Invocation;
using Spectre.Console;
using WinApp.Cli.Helpers;

namespace WinApp.Cli.Commands;

internal class WinAppRootCommand : RootCommand, IShortDescription
{
    public string ShortDescription => "Create, run, debug, test, and package Windows apps";
    internal static Option<bool> VerboseOption = new Option<bool>("--verbose", "-v")
    {
        Description = "Enable verbose output"
    };

    internal static Option<bool> QuietOption = new Option<bool>("--quiet", "-q")
    {
        Description = "Suppress progress messages"
    };

    internal static Option<bool> JsonOption = new Option<bool>("--json")
    {
        Description = "Format output as JSON"
    };

    internal static readonly Option<bool> CliSchemaOption = new("--cli-schema")
    {
        Description = "Output the complete CLI command structure as JSON for tooling, scripting, and LLM integration. Includes all commands, options, arguments, and their descriptions.",
        Arity = ArgumentArity.Zero,
        Recursive = true,
        Hidden = false,
        Action = new PrintCliSchemaAction()
    };

    internal static readonly Option<string?> CallerOption = new("--caller")
    {
        Description = "Identifies the caller (e.g., nuget-package, npm). Used for telemetry.",
        Recursive = true,
        Hidden = true
    };

    internal static readonly Option<string?> GuestCommentsOption = new("--guest-comments")
    {
        Recursive = true,
        Hidden = true,
    };

    internal static readonly Option<string?> GuestInspectionOption = new("--guest-inspection")
    {
        Recursive = true,
        Hidden = true,
    };

    internal static readonly Option<string?> ProjectFrameworkOption = new("--project-framework")
    {
        Description = "Allow-listed project framework supplied by an integrated caller. Used for telemetry.",
        Recursive = true,
        Hidden = true
    };

    private class PrintCliSchemaAction : SynchronousCommandLineAction
    {
        public override bool Terminating => true;

        public override int Invoke(ParseResult parseResult)
        {
            CliSchema.PrintCliSchema(parseResult.CommandResult, parseResult.InvocationConfiguration.Output);
            return 0;
        }
    }

    public WinAppRootCommand(
        InitCommand initCommand,
        NewCommand newCommand,
        RestoreCommand restoreCommand,
        PackageCommand packageCommand,
        ManifestCommand manifestCommand,
        UpdateCommand updateCommand,
        CreateDebugIdentityCommand createDebugIdentityCommand,
        EmbedIdentityCommand embedIdentityCommand,
        RunCommand runCommand,
        DevToolsCommand devToolsCommand,
        UnregisterCommand unregisterCommand,
        GetWinappPathCommand getWinappPathCommand,
        ConfigCommand configCommand,
        CertCommand certCommand,
        SignCommand signCommand,
        AzSignCommand azSignCommand,
        ToolCommand toolCommand,
        MSStoreCommand msStoreCommand,
        IAnsiConsole ansiConsole,
        CreateExternalCatalogCommand createExternalCatalogCommand,
        CompleteCommand completeCommand,
        FindUiCommand findUiCommand,
        AskCommand askCommand,
        UiCommand uiCommand,
        GuestAgentCommand guestAgentCommand,
        GuestDesktopCaptureCommand guestDesktopCaptureCommand,
        GuestRuntimeCommand guestRuntimeCommand,
        GuestLaunchCommand guestLaunchCommand,
        GuestCommentRelayCommand guestCommentRelayCommand,
        GuestDevToolsLaunchCommand guestDevToolsLaunchCommand,
        GuestDevToolsHostCommand guestDevToolsHostCommand,
        TargetCommand targetCommand,
        FindApiCommand findApiCommand,
        PerfCommand? perfCommand = null,
        MigrationCommand? migrationCommand = null) : base("Create, run, debug, test, and package Windows apps from the command line. Works with WinUI and any other (cross-platform) app framework targeting Windows, and manages Windows SDKs, package identity, manifests, and certificates.")
    {
        Subcommands.Add(initCommand);
        Subcommands.Add(newCommand);
        Subcommands.Add(restoreCommand);
        Subcommands.Add(packageCommand);
        Subcommands.Add(manifestCommand);
        Subcommands.Add(updateCommand);
        Subcommands.Add(createDebugIdentityCommand);
        Subcommands.Add(embedIdentityCommand);
        Subcommands.Add(runCommand);
        Subcommands.Add(devToolsCommand);
        Subcommands.Add(unregisterCommand);
        Subcommands.Add(getWinappPathCommand);
        Subcommands.Add(configCommand);
        Subcommands.Add(certCommand);
        Subcommands.Add(signCommand);
        Subcommands.Add(azSignCommand);
        Subcommands.Add(toolCommand);
        Subcommands.Add(msStoreCommand);
        Subcommands.Add(createExternalCatalogCommand);
        Subcommands.Add(findUiCommand);
        Subcommands.Add(askCommand);
        Subcommands.Add(uiCommand);
        Subcommands.Add(findApiCommand);
        if (migrationCommand is not null)
        {
            Subcommands.Add(migrationCommand);
        }
        if (perfCommand is not null)
        {
            Subcommands.Add(perfCommand);
        }
        Subcommands.Add(completeCommand);
        Subcommands.Add(guestAgentCommand);
        Subcommands.Add(guestDesktopCaptureCommand);
        Subcommands.Add(guestRuntimeCommand);
        Subcommands.Add(guestLaunchCommand);
        Subcommands.Add(guestCommentRelayCommand);
        Subcommands.Add(guestDevToolsLaunchCommand);
        Subcommands.Add(guestDevToolsHostCommand);
        Subcommands.Add(targetCommand);

        Options.Add(CliSchemaOption);
        Options.Add(CallerOption);
        Options.Add(GuestCommentsOption);
        Options.Add(GuestInspectionOption);
        Options.Add(ProjectFrameworkOption);
        Options.Add(ExecutionTargetSelection.UnsupportedOnOption);

        foreach (var targetAwareCommand in Subcommands.OfType<ITargetAwareCommand>().Cast<Command>())
        {
            targetAwareCommand.Options.Add(ExecutionTargetSelection.OnOption);
            targetAwareCommand.Options.Add(ExecutionTargetSelection.ExpectSandboxOption);
        }

        targetCommand.Options.Add(ExecutionTargetSelection.ExpectSandboxOption);

        // Reject unknown options/arguments so typos and removed flags fail loudly
        TreatUnmatchedTokensAsErrors = true;

        // -v is taken by --verbose, so follow the common convention of -V for version
        Options.OfType<VersionOption>().First().Aliases.Add("-V");

        // Replace the default help with a custom categorized help screen
        var helpOption = Options.OfType<HelpOption>().First();
        helpOption.Action = new CustomHelpAction(this, ansiConsole,
            ("Set Up & Run", [typeof(NewCommand), typeof(MigrationCommand), typeof(InitCommand), typeof(RestoreCommand), typeof(UpdateCommand), typeof(RunCommand), typeof(CreateDebugIdentityCommand), typeof(UnregisterCommand), typeof(TargetCommand)]),
            ("Develop & Test", [typeof(AskCommand), typeof(FindUiCommand), typeof(FindApiCommand), typeof(DevToolsCommand), typeof(UiCommand), typeof(PerfCommand)]),
            ("Package, Sign & Publish", [typeof(PackageCommand), typeof(ManifestCommand), typeof(CertCommand), typeof(SignCommand), typeof(AzSignCommand), typeof(MSStoreCommand)]),
            ("Advanced", [typeof(EmbedIdentityCommand), typeof(CreateExternalCatalogCommand), typeof(ToolCommand), typeof(GetWinappPathCommand), typeof(ConfigCommand)])
        );
    }
}
