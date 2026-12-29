// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.CommandLine;
using System.CommandLine.Parsing;
using System.Diagnostics;
using System.Runtime.ExceptionServices;
using Microsoft.Extensions.Logging;
using Spectre.Console;
using WinApp.Cli.Helpers;
using WinApp.Cli.Services.InteractiveDesktop;
using WinApp.UIAutomation.Probe;
using WinApp.UIAutomation.Probe.Exploration;

namespace WinApp.Cli.Commands;

internal sealed class UiExploreCommand : Command, IShortDescription, ICompactHelpGroup
{
    public string ShortDescription => "Discover UI states for other commands to check";
    string ICompactHelpGroup.GoldenPath =>
        "  winapp ui explore start -a <app> --output <directory>\n" +
        "  winapp ui explore next <session> --json\n" +
        "  Run your checks while the state stays in place.\n" +
        "  winapp ui explore complete <session> <state>\n" +
        "  Repeat next/checks/complete, then finish <session> to restore.";
    IReadOnlyList<(string Category, Type[] CommandTypes)> ICompactHelpGroup.Categories { get; } =
        [("Commands", [typeof(UiExploreStartCommand), typeof(UiExploreNextCommand), typeof(UiExploreCompleteCommand), typeof(UiExploreFinishCommand)])];
    IReadOnlyList<(string Name, string Description)> ICompactHelpGroup.GroupOptions { get; } =
        [("--json", "Return the session and state token as JSON"), ("--on local", "Local execution only"), ("-h, --help", "Show help")];
    string ICompactHelpGroup.TargetUsage => "";
    IReadOnlyDictionary<string, string> ICompactHelpGroup.Synonyms { get; } = new Dictionary<string, string>();
    IReadOnlyList<string> ICompactHelpGroup.CommonCommands { get; } = ["start", "next", "complete", "finish"];
    internal static readonly Argument<string> SessionArgument = new("session") { Description = "exploration.json returned by start" };
    internal static readonly Argument<string> StateArgument = new("state") { Description = "State token returned by next" };
    internal static readonly Option<string> OutputOption = new("--output") { Required = true, Description = "New directory for the session and state evidence" };
    internal static readonly Option<string?> ResumeOption = new("--resume") { Description = "Continue route coverage from a safely finished session" };
    internal static readonly Option<int> MaxPagesOption = new("--max-pages") { DefaultValueFactory = _ => 0, Description = "Maximum completed pages; 0 means no page limit" };
    internal static readonly Option<int> MaxActionsOption = new("--max-actions") { DefaultValueFactory = _ => 96, Description = "Session UI movement budget" };
    internal static readonly Option<int> MaxStatesOption = new("--max-states") { DefaultValueFactory = _ => 128, Description = "Session state budget" };
    internal static readonly Option<int> TimeoutOption = new("--timeout") { DefaultValueFactory = _ => 600, Description = "Session lifetime in seconds, including time spent checking states" };

    public UiExploreCommand(UiExploreStartCommand start, UiExploreNextCommand next,
        UiExploreCompleteCommand complete, UiExploreFinishCommand finish)
        : base("explore", "Discover one UI state at a time. Run your checks, confirm completion, then advance. No built-in accessibility check.")
    {
        Subcommands.Add(start);
        Subcommands.Add(next);
        Subcommands.Add(complete);
        Subcommands.Add(finish);
        Options.Add(WinAppRootCommand.JsonOption);
    }

    public sealed class Handler(IUiTargetResolver targetResolver, ISystemUiQuery systemQuery,
        IAnsiConsole console, IInteractiveDesktopLock desktopLock, ILogger<UiExploreCommand> logger)
        : UiCoordinatedAction(desktopLock, logger)
    {
        protected override string Operation => "ui explore";
        protected override UiTurnMode ResolveMode(ParseResult parseResult) => UiTurnMode.DesktopExclusive;

        protected override int? Preflight(ParseResult parseResult)
        {
            var json = parseResult.GetValue(WinAppRootCommand.JsonOption);
            try
            {
                if (parseResult.CommandResult.Command.Name == "start")
                {
                    if (string.IsNullOrWhiteSpace(parseResult.GetValue(SharedUiOptions.AppOption))
                        && parseResult.GetValue(SharedUiOptions.WindowOption) is null)
                    {
                        const string message = "Target app required. Use -a <app> or -w <hwnd>.";
                        logger.LogError("{Symbol} {Message}", UiSymbols.Error, message);
                        UiJsonError.Emit(json, UiJsonError.CodeMissingApp, message, errorOut: parseResult.InvocationConfiguration.Error);
                        return 1;
                    }
                    if (parseResult.GetValue(MaxPagesOption) < 0 || parseResult.GetValue(MaxActionsOption) <= 0
                        || parseResult.GetValue(MaxStatesOption) <= 0 || parseResult.GetValue(TimeoutOption) <= 0)
                    {
                        throw new ArgumentException("Budgets must be positive; --max-pages also accepts 0.");
                    }
                    var output = Path.GetFullPath(parseResult.GetValue(OutputOption)!);
                    if (Directory.Exists(output) || File.Exists(output))
                    {
                        throw new ArgumentException("Choose a new output directory; existing evidence is never overwritten.");
                    }
                    if (parseResult.GetValue(ResumeOption) is { } resume) { _ = UiExploreSession.ReadReport(Path.GetFullPath(resume)); }
                }
                else
                {
                    var path = Path.GetFullPath(parseResult.GetValue(SessionArgument)!);
                    var report = UiExploreSession.ReadReport(path);
                    if (!string.Equals(Path.GetFullPath(Path.Combine(report.Options!.Output, "exploration.json")), path, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new ArgumentException("Use the original session path. To continue a moved report, start a new session with --resume.");
                    }
                    if (parseResult.CommandResult.Command.Name == "complete"
                        && report.States.LastOrDefault()?.Id != parseResult.GetValue(StateArgument))
                    {
                        throw new ArgumentException("Use the pending state token returned by next.");
                    }
                }
                return null;
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException
                or System.Text.Json.JsonException or UiExploreStoppedException)
            {
                logger.LogError("{Symbol} {Message}", UiSymbols.Error, ex.Message);
                UiJsonError.Emit(json, UiJsonError.CodeInvalidArguments, ex.Message, errorOut: parseResult.InvocationConfiguration.Error);
                return 1;
            }
        }

        protected override async Task<int> ExecuteAsync(ParseResult parseResult, IUiTurn turn, CancellationToken cancellationToken)
        {
            var json = parseResult.GetValue(WinAppRootCommand.JsonOption);
            try
            {
                UiExploreSession session;
                var operation = parseResult.CommandResult.Command.Name;
                if (operation == "start")
                {
                    UiTarget target;
                    await using (await turn.EnterAsync(cancellationToken))
                    {
                        target = await targetResolver.ResolveAsync(parseResult.GetValue(SharedUiOptions.AppOption),
                            parseResult.GetValue(SharedUiOptions.WindowOption), cancellationToken);
                    }
                    if (target.WindowHandle <= 0 || target.ProcessId <= 0)
                    {
                        throw new UiExploreStoppedException("An explicit live window is required. Use ui list-windows and select it with -w.");
                    }
                    var root = systemQuery.GetRootWindow(target.WindowHandle);
                    using var process = Process.GetProcessById(target.ProcessId);
                    var pinned = new ProbeWindowTarget(target.ProcessId, root, process.StartTime.ToUniversalTime());
                    session = await UiExploreSession.StartAsync(new UiExploreWorker(pinned, systemQuery, turn.EnterAsync),
                        new UiExploreOptions(Path.GetFullPath(parseResult.GetValue(OutputOption)!),
                            parseResult.GetValue(MaxPagesOption), parseResult.GetValue(MaxActionsOption),
                            parseResult.GetValue(MaxStatesOption), parseResult.GetValue(TimeoutOption),
                            parseResult.GetValue(ResumeOption)), cancellationToken);
                }
                else
                {
                    var path = Path.GetFullPath(parseResult.GetValue(SessionArgument)!);
                    using var sessionLock = new FileStream($"{path}.lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                    var report = UiExploreSession.ReadReport(path);
                    session = new UiExploreSession(new UiExploreWorker(report.Target, systemQuery, turn.EnterAsync), report.Options!, report);
                    switch (operation)
                    {
                        case "next": await session.AdvanceAsync(cancellationToken); break;
                        case "complete": await session.CompleteAsync(parseResult.GetValue(StateArgument)!, cancellationToken); break;
                        case "finish": await session.FinishAsync(cancellationToken); break;
                    }
                }
                var result = session.Result();
                if (json) { console.Profile.Out.Writer.WriteLine(session.ResultJson()); }
                else
                {
                    console.WriteLine($"Exploration: {result.Status}; states: {result.States}; actions: {result.Actions}");
                    console.WriteLine($"Session: {result.Session}");
                    if (result.Status == "awaiting_completion")
                    {
                        console.WriteLine($"Check state {result.State}, then run: winapp ui explore complete \"{result.Session}\" \"{result.State}\"");
                    }
                    if (result.StopReason is not null) { console.WriteLine($"Stop reason: {result.StopReason}"); }
                    if (result.Status == "stopped")
                    {
                        console.WriteLine($"End the session with: winapp ui explore finish \"{result.Session}\"");
                    }
                }
                if (result.StopReason == "cancelled") { return 130; }
                return result.Restoration.Status == "incomplete" || result.StopReason is not (null or "page_limit"
                    or "state_limit" or "action_limit" or "session_deadline" or "discovered_permitted_routes_accounted" or "session_finished") ? 1 : 0;
            }
            catch (UiExploreInfrastructureException ex)
            {
                ExceptionDispatchInfo.Capture(ex.InnerException!).Throw();
                throw;
            }
            catch (Exception ex) when (!IsCoordinationFault(ex))
            {
                logger.LogError("{Symbol} {Message}", UiSymbols.Error, ex.Message);
                UiJsonError.Emit(json, UiJsonError.CodeInternalError, ex.Message, errorOut: parseResult.InvocationConfiguration.Error);
                return 1;
            }
        }
    }
}

internal sealed class UiExploreStartCommand : Command, IShortDescription, IHelpExamples
{
    public string ShortDescription => "Create an exploration session without moving";
    public IReadOnlyList<string> Examples { get; } = ["winapp ui explore start -a <app> --output <directory> --json"];
    public UiExploreStartCommand() : base("start", "Discover the target and create a session without moving it.")
    {
        Options.Add(SharedUiOptions.AppOption);
        Options.Add(SharedUiOptions.WindowOption);
        Options.Add(UiExploreCommand.OutputOption);
        Options.Add(UiExploreCommand.ResumeOption);
        Options.Add(UiExploreCommand.MaxPagesOption);
        Options.Add(UiExploreCommand.MaxActionsOption);
        Options.Add(UiExploreCommand.MaxStatesOption);
        Options.Add(UiExploreCommand.TimeoutOption);
        Options.Add(WinAppRootCommand.JsonOption);
    }
}

internal sealed class UiExploreNextCommand : Command, IShortDescription, IHelpExamples
{
    public string ShortDescription => "Reach one state for other commands to check";
    public IReadOnlyList<string> Examples { get; } = ["winapp ui explore next <session> --json"];
    public UiExploreNextCommand() : base("next", "Reach the next state, or return the same pending state without moving.")
    {
        Arguments.Add(UiExploreCommand.SessionArgument);
        Options.Add(WinAppRootCommand.JsonOption);
    }
}

internal sealed class UiExploreCompleteCommand : Command, IShortDescription, IHelpExamples
{
    public string ShortDescription => "Confirm checks finished without advancing";
    public IReadOnlyList<string> Examples { get; } = ["winapp ui explore complete <session> <state> --json"];
    public UiExploreCompleteCommand() : base("complete", "Confirm all checks finished for this state; does not advance.")
    {
        Arguments.Add(UiExploreCommand.SessionArgument);
        Arguments.Add(UiExploreCommand.StateArgument);
        Options.Add(WinAppRootCommand.JsonOption);
    }
}

internal sealed class UiExploreFinishCommand : Command, IShortDescription, IHelpExamples
{
    public string ShortDescription => "End exploration and restore verified positions";
    public IReadOnlyList<string> Examples { get; } = ["winapp ui explore finish <session> --json"];
    public UiExploreFinishCommand() : base("finish", "End the session and restore only verified original UI positions.")
    {
        Arguments.Add(UiExploreCommand.SessionArgument);
        Options.Add(WinAppRootCommand.JsonOption);
    }
}
