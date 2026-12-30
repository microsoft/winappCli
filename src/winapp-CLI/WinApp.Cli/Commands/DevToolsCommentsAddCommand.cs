// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.CommandLine;
using System.CommandLine.Invocation;
using System.CommandLine.Parsing;
using Microsoft.Windows.SDK.BuildTools.WinApp.UIAutomation;
using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Spectre.Console;
using WinApp.Cli.Services;
using WinApp.Cli.Services.DevTools;
using WinApp.Cli.Services.DevTools.Comments;

namespace WinApp.Cli.Commands;

internal class DevToolsCommentsAddCommand : Command, IShortDescription, IHelpExamples
{
    public string ShortDescription => "Add a UI review comment anchored to a source element";

    public IReadOnlyList<string> Examples { get; } =
    [
        "winapp devtools comments add <selector> -a <app> --text \"<text>\"",
        "winapp devtools comments add --file App.cs --line 35 --text \"<text>\"",
        "winapp devtools comments add --id <id> --from-selection -a <app>",
    ];

    public static Argument<string?> SelectorArgument { get; } = new("selector")
    {
        Description = "Element to comment on in a running DevTools app (requires --app), the same as --from-element: " +
            "the selector printed in brackets, an x:Name, an AutomationId, or a handle.",
        Arity = ArgumentArity.ZeroOrOne,
    };
    public static Option<string?> TextOption { get; } = new("--text", "-t") { Description = "The comment text. Required, except when --id re-anchors an existing comment." };
    public static Option<string?> IdOption { get; } = new("--id") { Description = "Create or replace the comment with this ID. With --from-selection or an element selector and no --text, re-anchors it and keeps its text." };
    public static Option<string?> KindOption { get; } = new("--kind") { Description = "Triage: visual | binding | behavior | a11y | other." };
    public static Option<bool> FromSelectionOption { get; } = new("--from-selection") { Description = "Use the picked element in a running DevTools app (requires --app)." };
    public static Option<string?> FromElementOption { get; } = new("--from-element") { Description = "Use an element's x:Name, handle or DevTools selector in a running DevTools app (requires --app)." };
    public static Option<string?> AppOption { get; } = new("--app", "-a") { Description = "Live capture and marker target: PID, process name, or window title." };
    public static Option<string?> FileOption { get; } = new("--file") { Description = "Source file the element lives in (MainWindow.xaml, or App.cs for a Reactor call site)." };
    public static Option<int?> LineOption { get; } = new("--line") { Description = "Source line. For a .cs file, the line of the Reactor call site." };
    public static Option<int?> ColumnOption { get; } = new("--column") { Description = "Source column. For a .cs file, picks one call site on a line with several." };
    public static Option<string?> SourceUriOption { get; } = new("--source-uri") { Description = "Raw ms-appx:/// URI, if known.", Hidden = true };
    public static Option<string?> TypeOption { get; } = new("--type") { Description = "Element control type (e.g. Button).", Hidden = true };
    public static Option<string?> NameOption { get; } = new("--name") { Description = "Element x:Name." };
    public static Option<string?> AutomationIdOption { get; } = new("--automation-id") { Description = "Element AutomationId.", Hidden = true };
    public static Option<string?> ContentOption { get; } = new("--content") { Description = "Element Content/Text snippet (for fuzzy match).", Hidden = true };
    public static Option<string?> TreePathOption { get; } = new("--tree-path") { Description = "Structural path from root (last-resort disambiguator).", Hidden = true };
    public static Option<string?> PropertyOption { get; } = new("--property") { Description = "Property this comment is about, if authored from a property row.", Hidden = true };
    public static Option<string?> BoundsOption { get; } = new("--bounds") { Description = "Author-time bounds as \"x,y,w,h\" (DIP).", Hidden = true };
    public static Option<bool> WeakOption { get; } = new("--weak") { Description = "Mark the anchor weak (uninstrumented / low-confidence identity).", Hidden = true };
    public static Option<bool> TemplatedOption { get; } = new("--templated") { Description = "Mark the element as living inside a template.", Hidden = true };
    public static Option<bool> ConfirmLikelySourceOption { get; } = new("--confirm-likely-source")
    {
        Description = "Confirm the displayed likely source declaration for this capture; its compiled identity is unverified.",
    };

    public DevToolsCommentsAddCommand()
        : base("add", "Author a source-anchored UI review comment into .winapp/ui-comments.json.")
    {
        Arguments.Add(SelectorArgument);
        Options.Add(TextOption);
        Options.Add(IdOption);
        Options.Add(KindOption);
        Options.Add(FromSelectionOption);
        Options.Add(FromElementOption);
        Options.Add(AppOption);
        Options.Add(FileOption);
        Options.Add(LineOption);
        Options.Add(ColumnOption);
        Options.Add(SourceUriOption);
        Options.Add(TypeOption);
        Options.Add(NameOption);
        Options.Add(AutomationIdOption);
        Options.Add(ContentOption);
        Options.Add(TreePathOption);
        Options.Add(PropertyOption);
        Options.Add(BoundsOption);
        Options.Add(WeakOption);
        Options.Add(TemplatedOption);
        Options.Add(ConfirmLikelySourceOption);
        Options.Add(CommentsSharedOptions.SourceRootOption);
        Options.Add(WinAppRootCommand.JsonOption);
    }

    public class Handler(
        ICommentStore store,
        ICommentAnchorResolver resolver,
        ICommentPusher pusher,
        IUiTargetResolver targetResolver,
        ICurrentDirectoryProvider currentDirectory,
        IAnsiConsole ansiConsole,
        ILogger<DevToolsCommentsAddCommand> logger,
        ExecutionTargets.GuestAgent.GuestCommentContext? guestComments = null,
        IWinappDirectoryService? winappDirectories = null,
        ProjectAssetsLocator? assetsLocator = null) : AsynchronousCommandLineAction
    {
        public override Task<int> InvokeAsync(ParseResult parseResult, CancellationToken cancellationToken = default)
        {
            var json = parseResult.GetValue(WinAppRootCommand.JsonOption);
            var text = parseResult.GetValue(TextOption);
            var kind = parseResult.GetValue(KindOption);
            var recapture = text is null && Nullify(parseResult.GetValue(IdOption)) is not null &&
                (parseResult.GetValue(FromSelectionOption) || Nullify(parseResult.GetValue(FromElementOption)) is not null ||
                    Nullify(parseResult.GetValue(SelectorArgument)) is not null);

            if (string.IsNullOrWhiteSpace(text) && !recapture)
            {
                return Task.FromResult(Fail(ansiConsole, json, "Comment text is required (--text)."));
            }

            if (kind is not null && !CommentKind.IsValid(kind))
            {
                return Task.FromResult(Fail(ansiConsole, json, $"Invalid --kind '{kind}'. Allowed: {string.Join(", ", CommentKind.All)}."));
            }

            // Live capture from an element in a running --devtools app: either the one the developer picked
            // (--from-selection) or a named/handle-addressed one (--from-element, which is how a script or a
            // protocol client authors a comment with nobody at the app). Populates a bundle that explicit flags
            // below can supplement without contradicting the captured identity.
            CapturedElement? captured = null;
            var fromSelection = parseResult.GetValue(FromSelectionOption);
            var fromElement = Nullify(parseResult.GetValue(FromElementOption));
            var selector = Nullify(parseResult.GetValue(SelectorArgument));
            if (selector is not null && fromElement is not null)
            {
                return Task.FromResult(Fail(ansiConsole, json, "Pass the element once: as <selector> or with --from-element."));
            }
            fromElement ??= selector;
            var app = parseResult.GetValue(AppOption);
            uint? appPid = null;
            if (fromSelection && fromElement is not null)
            {
                return Task.FromResult(Fail(ansiConsole, json, "--from-selection and --from-element are alternatives; pass one."));
            }

            if (fromSelection || fromElement is not null)
            {
                var flag = fromElement is null ? "--from-selection" : "--from-element";
                if (string.IsNullOrWhiteSpace(app))
                {
                    return Task.FromResult(Fail(ansiConsole, json, $"{flag} requires --app <pid|name> naming the running --devtools app."));
                }

                if (!TryResolvePid(targetResolver, app, cancellationToken, out var pid, out var pidError))
                {
                    return Task.FromResult(Fail(ansiConsole, json, pidError!));
                }

                appPid = pid;
                var result = fromElement is null
                    ? CommentSelectionCapture.Capture(pid, cancellationToken)
                    : CommentSelectionCapture.CaptureElement(pid, fromElement, cancellationToken);
                switch (result.Status)
                {
                    case CaptureStatus.Failed when result.Candidates.Count > 0 && json:
                        return Task.FromResult(Fail(ansiConsole, json,
                            $"{result.Error?.Message} {string.Join(", ", result.Candidates.Select(candidate => candidate.Selector))}"));
                    case CaptureStatus.Failed when result.Candidates.Count > 0:
                        Fail(ansiConsole, json, result.Error?.Message ?? "Element capture failed.");
                        foreach (var candidate in result.Candidates)
                        {
                            DevToolsRender.WriteMarkupLine(ansiConsole, "  " + DevToolsRender.Match(candidate));
                        }
                        return Task.FromResult(1);
                    case CaptureStatus.Failed:
                        return Task.FromResult(Fail(ansiConsole, json, result.Error?.Message ?? "Element capture failed."));
                    case CaptureStatus.NoAgent:
                        return Task.FromResult(Fail(ansiConsole, json, $"No DevTools tap answered for pid {pid}. Launch the app with 'winapp run <app> --devtools on'."));
                    case CaptureStatus.NoSelection when fromElement is not null:
                        return Task.FromResult(Fail(ansiConsole, json, $"No element '{fromElement}' in the app's visual tree. Pass an x:Name or a handle from 'winapp devtools inspect'."));
                    case CaptureStatus.NoSelection:
                        return Task.FromResult(Fail(ansiConsole, json, "Nothing is picked. In the app's DevTools toolbar click Pick, select an element, then re-run."));
                    default:
                        captured = result.Element;
                        break;
                }
            }
            else if (!string.IsNullOrWhiteSpace(app))
            {
                return Task.FromResult(Fail(ansiConsole, json, "--app only applies with --from-selection or --from-element."));
            }
            else if (guestComments is { ScopedInspection: true, Process: { } process })
            {
                appPid = checked((uint)process.ProcessId);
            }

            if (captured is not null)
            {
                foreach (var (option, value) in new[]
                {
                    (NameOption, captured.Name),
                    (TypeOption, captured.Type),
                    (AutomationIdOption, captured.AutomationId),
                })
                {
                    var supplied = Nullify(parseResult.GetValue(option));
                    var expected = Nullify(value);
                    if (option == TypeOption)
                    {
                        supplied = CommentSelectionCapture.ShortType(supplied);
                        expected = CommentSelectionCapture.ShortType(expected);
                    }
                    // A captured declaration makes an absent x:Name known, rather than missing metadata.
                    var known = expected is not null || option == NameOption && captured.Authored is not null;
                    if (supplied is not null && known && supplied != expected)
                    {
                        return Task.FromResult(Fail(ansiConsole, json,
                            $"{option.Name} '{supplied}' conflicts with the captured element's value '{expected ?? "(unnamed)"}'. " +
                            "Remove the override or capture the intended element. Nothing was saved."));
                    }
                }
            }

            var explicitSourceRoot = parseResult.GetValue(CommentsSharedOptions.SourceRootOption);
            var hostBound = guestComments?.Process is not null;
            // A captured app that reports no project folder would otherwise save wherever this command happens to run.
            if (captured is not null && captured.CommentRoot is null && explicitSourceRoot is null && !hostBound)
            {
                return Task.FromResult(Fail(ansiConsole, json,
                    $"Process {appPid} has no project folder, so winapp doesn't know where to save this comment. " +
                    "Pass --source-root <project folder>. Nothing was saved."));
            }
            var sourceRoot = explicitSourceRoot ?? captured?.CommentRoot ?? currentDirectory.GetCurrentDirectory();
            if (!hostBound && IsGlobalWinappStore(sourceRoot, winappDirectories ?? new WinappDirectoryService(currentDirectory), out var globalDirectory))
            {
                return Task.FromResult(Fail(ansiConsole, json,
                    $"Comments can't be saved in winapp's own folder ({globalDirectory}). " +
                    "Run this from your project folder, or pass --source-root <project folder>. " +
                    "If a git repository encloses your project, run 'git init' in the project folder. Nothing was saved."));
            }
            Comment? previous = null;
            if (recapture)
            {
                try
                {
                    previous = store.Get(store.GetStorePath(new DirectoryInfo(sourceRoot)), Nullify(parseResult.GetValue(IdOption))!);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CommentStoreCorruptException or JsonException)
                {
                    return Task.FromResult(Fail(ansiConsole, json, Helpers.CliErrorText.Of(ex)));
                }
                if (previous is null)
                {
                    return Task.FromResult(Fail(ansiConsole, json,
                        $"No comment '{parseResult.GetValue(IdOption)}' to re-anchor. Pass --text to create it."));
                }
                text = previous.Text;
                kind ??= previous.Kind;
            }
            if (captured?.SourceProvenance == "likely-source-line" && !parseResult.GetValue(ConfirmLikelySourceOption))
            {
                return Task.FromResult(Fail(ansiConsole, json,
                    $"Likely source: {captured.SourceFile}:{captured.Line}. {captured.SourceEvidence} " +
                    "Review get-source, then pass --confirm-likely-source to anchor this comment. Nothing was saved."));
            }
            CommentBounds? bounds;
            if (!TryParseBounds(parseResult.GetValue(BoundsOption), out bounds))
            {
                return Task.FromResult(Fail(ansiConsole, json, "Invalid --bounds; expected \"x,y,w,h\"."));
            }

            var now = CommentTimestamps.Now();
            var providedId = Nullify(parseResult.GetValue(IdOption));
            var overridesSource = Nullify(parseResult.GetValue(FileOption)) is not null ||
                Nullify(parseResult.GetValue(SourceUriOption)) is not null ||
                parseResult.GetValue(LineOption) is not null || parseResult.GetValue(ColumnOption) is not null ||
                captured?.SourceRoot is { Length: > 0 } capturedRoot && !CommentStoreLocator.SameProject(capturedRoot, sourceRoot);
            var overridesIdentity = Nullify(parseResult.GetValue(TypeOption)) is not null ||
                Nullify(parseResult.GetValue(NameOption)) is not null || Nullify(parseResult.GetValue(AutomationIdOption)) is not null ||
                Nullify(parseResult.GetValue(TreePathOption)) is not null;
            var authored = !overridesSource && !overridesIdentity && captured?.Authored is { } evidence &&
                CommentStoreLocator.SameProject(evidence.ProjectRoot, sourceRoot) ? evidence : null;
            var csharp = !overridesSource && !overridesIdentity && captured?.CSharp is { } callSite &&
                CommentStoreLocator.SameProject(callSite.ProjectRoot, sourceRoot) ? callSite : null;
            var comment = new Comment
            {
                Id = providedId ?? "cmt_" + Guid.NewGuid().ToString("N")[..12],
                Text = text!,
                Status = previous?.Status ?? CommentStatus.Open,
                Kind = kind,
                CreatedAt = now,
                UpdatedAt = now,
                Author = Environment.UserName,
                ProjectRoot = Path.GetFullPath(sourceRoot),
                Anchor = new CommentAnchor
                {
                    SourceFile = Nullify(parseResult.GetValue(FileOption)) ?? captured?.SourceFile,
                    SourceUri = Nullify(parseResult.GetValue(SourceUriOption)) ?? captured?.SourceUri,
                    Line = parseResult.GetValue(LineOption) ?? captured?.Line,
                    Column = parseResult.GetValue(ColumnOption) ?? captured?.Column,
                    SourceProvenance = overridesSource && captured?.SourceProvenance is not null ? "user-specified" :
                        captured?.SourceProvenance == "likely-source-line" ? "user-confirmed-likely-source" : captured?.SourceProvenance,
                    SourceEvidence = captured?.SourceEvidence,
                    RawLine = captured?.RawLine,
                    RawColumn = captured?.RawColumn,
                    Authored = authored,
                    CSharp = csharp,
                    Weak = parseResult.GetValue(WeakOption),
                    Templated = parseResult.GetValue(TemplatedOption) || authored?.Templated == true,
                    ElementPath = captured?.ElementPath,
                    Identity = new CommentIdentity
                    {
                        Type = Nullify(parseResult.GetValue(TypeOption)) ?? captured?.Type,
                        Name = Nullify(parseResult.GetValue(NameOption)) ?? captured?.Name,
                        AutomationId = Nullify(parseResult.GetValue(AutomationIdOption)) ?? captured?.AutomationId,
                        Content = Nullify(parseResult.GetValue(ContentOption)) ?? captured?.Content,
                        TreePath = Nullify(parseResult.GetValue(TreePathOption)),
                    },
                },
            };

            var property = Nullify(parseResult.GetValue(PropertyOption));
            if (property is not null || bounds is not null || captured?.Style is not null || captured?.Brushes is not null ||
                captured?.WindowTitle is not null)
            {
                comment.Context = new CommentContext
                {
                    Property = property, WindowTitle = captured?.WindowTitle, Bounds = bounds, Style = captured?.Style, Brushes = captured?.Brushes,
                };
            }
            if (previous is not null)
            {
                comment.Resolution = previous.Resolution;
                comment.Context ??= previous.Context;
            }

            // Without a source file the anchor is weak: an agent has to search the project and must not guess.
            string? unanchored = null;
            if (string.IsNullOrEmpty(comment.Anchor.SourceFile))
            {
                comment.Anchor.Weak = true;
                if (captured is not null)
                {
                    unanchored = "Saved without a source location: " +
                        (captured.UnanchoredReason ?? "DevTools found no XAML declaration or C# call site for this element") +
                        ". An agent has to search for it by its type and text. To link it, add it again with " +
                        "--file <path> --line <line> (--source-root <project folder> for a file in another project).";
                }
            }
            else if (captured is null && comment.Anchor.SourceFile.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) &&
                UsesReactor(sourceRoot, comment.Anchor.SourceFile, assetsLocator is null ? null : assetsLocator.Evaluate))
            {
                if (CaptureCallSite(comment, sourceRoot) is { } refused)
                {
                    return Task.FromResult(Fail(ansiConsole, json, refused));
                }
            }
            else if (captured is null && comment.Anchor.Line is null && !comment.Anchor.Weak &&
                !string.IsNullOrEmpty(comment.Anchor.Identity.Name))
            {
                CaptureNamedDeclaration(comment, sourceRoot);
            }

            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var storePath = store.GetStorePath(new DirectoryInfo(sourceRoot));
                // Upsert when the caller supplied an id (the in-app editor re-saving an element edits in place);
                // otherwise append a fresh comment.
                var replaced = false;
                if (providedId is not null)
                {
                    comment = store.AddOrReplace(storePath, comment, out replaced);
                }
                else
                {
                    comment = store.Add(storePath, comment);
                }

                var verb = replaced ? "Updated" : "Added";
                logger.LogDebug("{Verb} comment {Id} in {Store}", verb, comment.Id, storePath);

                var warning = CommentsSharedOptions.RefreshViews(pusher, appPid, sourceRoot, storePath,
                    parseResult.GetValue(CommentsSharedOptions.SourceRootOption), cancellationToken);

                var view = CommentViewBuilder.ToView(comment, resolver, sourceRoot);
                if (json)
                {
                    var payload = new CommentResultPayload { Ok = true, Comment = view, Warning = warning, Unanchored = unanchored };
                    ansiConsole.Profile.Out.Writer.WriteLine(JsonSerializer.Serialize(payload, CommentsJsonContext.Output.CommentResultPayload));
                }
                else
                {
                    DevToolsRender.WriteMarkupLine(ansiConsole, $"[green]{verb}[/] comment [cyan]{Markup.Escape(comment.Id)}[/] → {Markup.Escape(storePath)}");
                    // The capture's own reason says why and how to link it, so it replaces the generic anchor warning.
                    if (unanchored is not null)
                    {
                        DevToolsRender.WriteMarkupLine(ansiConsole, $"[yellow]⚠ {Markup.Escape(unanchored)}[/]");
                    }
                    else if (CommentViewBuilder.AnchorHealthWarning(view) is string anchorWarning)
                    {
                        DevToolsRender.WriteMarkupLine(ansiConsole, $"[yellow]⚠ {Markup.Escape(anchorWarning)}[/]");
                    }
                    if (warning is not null)
                    {
                        DevToolsRender.WriteMarkupLine(ansiConsole, $"[yellow]{Markup.Escape(warning)}[/]");
                    }
                }

                return Task.FromResult(guestComments?.WriterExitCode(warning is not null, comment.Text != text) ?? 0);
            }
            catch (Exception ex)
            {
                return Task.FromResult(Fail(ansiConsole, json, Helpers.CliErrorText.Of(ex)));
            }
        }
    }

    internal static string? Nullify(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    // True when the store for this root would be winapp's global folder (%USERPROFILE%\.winapp), which holds caches and tools.
    internal static bool IsGlobalWinappStore(string sourceRoot, IWinappDirectoryService directories, out string globalDirectory)
    {
        globalDirectory = string.Empty;
        try
        {
            globalDirectory = directories.GetGlobalWinappDirectory().FullName;
            var global = Path.TrimEndingDirectorySeparator(Path.GetFullPath(globalDirectory));
            var store = Path.TrimEndingDirectorySeparator(Path.GetFullPath(CommentStoreLocator.Resolve(sourceRoot).WinappDirectory));
            return string.Equals(store, global, StringComparison.OrdinalIgnoreCase) ||
                store.StartsWith(global + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }
        catch (IOException)
        {
            return false;
        }
    }

    /// <summary>
    /// Whether the project a <c>--file *.cs</c> comment is in references Microsoft.UI.Reactor, so the line must be a
    /// Reactor call site. Any other C# file (a XAML app's code-behind) keeps a plain file and line anchor. The project
    /// is the nearest folder above the file (or the source root) with a .csproj. A file in no project is Reactor only as
    /// a .NET file-based app with <c>#:package Microsoft.UI.Reactor</c>. An unreadable file or project is not Reactor.
    /// </summary>
    internal static bool UsesReactor(string sourceRoot, string file, Func<string, string?>? evaluateAssetsFile = null)
    {
        try
        {
            var path = ResolveCSharpFile(sourceRoot, file);
            var start = path is not null ? Path.GetDirectoryName(path) : Path.GetFullPath(sourceRoot);
            for (var folder = start is null ? null : new DirectoryInfo(start); folder is not null; folder = folder.Parent)
            {
                var projects = folder.GetFiles("*.csproj");
                if (projects.Length == 0)
                {
                    continue;
                }
                return projects.Any(project => File.ReadAllText(project.FullName).Contains("Microsoft.UI.Reactor", StringComparison.OrdinalIgnoreCase)) ||
                    projects.Any(project => ProjectAssetsLocator.AssetsFileToRead(project.FullName, evaluateAssetsFile) is { } assets &&
                        File.Exists(assets) && File.ReadAllText(assets).Contains("\"Microsoft.UI.Reactor/", StringComparison.OrdinalIgnoreCase));
            }
            return path is not null && File.ReadLines(path).TakeWhile(line => line.StartsWith('#') || line.Trim().Length == 0)
                .Any(line => line.StartsWith("#:package Microsoft.UI.Reactor", StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// An offline <c>--file App.cs --line 35</c> comment names the one Reactor call site on that line (or the one at
    /// <c>--column</c>), so it gets the same C# anchor a live capture of that element would. Returns why it cannot.
    /// </summary>
    internal static string? CaptureCallSite(Comment comment, string sourceRoot)
    {
        var anchor = comment.Anchor;
        var file = anchor.SourceFile!;
        if (anchor.Line is not int line || line <= 0)
        {
            return $"A comment on {file} needs --line: the line of the Reactor call site (for example --file {file} --line 35).";
        }
        try
        {
            if (ResolveCSharpFile(sourceRoot, file) is not { } path)
            {
                return $"No single file '{file}' under {sourceRoot} or elsewhere in its repository. Pass its path relative to the project (for example ..\\Lib\\Panel.cs), or --source-root for its project.";
            }
            var root = Path.GetFullPath(sourceRoot);
            var relative = Path.GetRelativePath(root, path);
            var lines = CSharpSourceText.ReadLines(path, CSharpAnchorResolver.SourceBoundary(root));
            if (line > lines.Length)
            {
                return $"{relative} has {lines.Length} lines; there is no line {line}.";
            }
            var masked = CSharpSourceText.Mask(lines);
            var sites = CSharpSourceText.CallSites(masked[line - 1]);
            var at = $"{relative}:{line}";
            if (sites.Count == 0)
            {
                return $"{at} has no Reactor call site (a factory call such as Button(...)). Nothing was saved.";
            }
            CSharpCallSite site;
            if (anchor.Column is int column)
            {
                var chosen = sites.LastOrDefault(candidate => candidate.Column <= column);
                if (chosen is null)
                {
                    return $"{at} has no Reactor call site at or before column {column}: {Describe(sites, at)}. Nothing was saved.";
                }
                site = chosen;
            }
            else if (sites.Count > 1)
            {
                return $"{at} has {sites.Count} Reactor call sites: {Describe(sites, at)}. Pass --column to choose one. Nothing was saved.";
            }
            else
            {
                site = sites[0];
            }
            var text = CSharpSourceText.Redact(lines[line - 1]);
            anchor.CSharp = new CommentCSharpAnchor
            {
                ProjectRoot = root,
                SourceFile = relative,
                Line = line,
                Column = site.Column,
                LineHash = CSharpSourceText.LineHash(text),
                LineText = CSharpSourceText.StoredText(text),
                Factory = site.Name,
                FactoryIndex = CSharpAnchorResolver.FactoryIndex(sites, site.Name, site.Column),
                Element = site.Name,
                Component = CSharpSourceText.EnclosingType(masked, line),
                Exact = true,
            };
            anchor.SourceFile = relative;
            anchor.Column = site.Column;
            anchor.SourceProvenance = "user-specified";
            anchor.Weak = false;
            anchor.Identity.Type ??= site.Name;
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return ex.Message;
        }

        static string Describe(IReadOnlyList<CSharpCallSite> sites, string at) =>
            string.Join(", ", sites.Select(site => $"{at}:{site.Column} {site.Name}"));
    }

    /// <summary>
    /// A <c>.cs</c> path under the project root, a leaf name that names exactly one file there, or a path to a file
    /// elsewhere in the project's repository (a referenced project or a linked file: <c>..\Lib\Panel.cs</c> or absolute).
    /// </summary>
    internal static string? ResolveCSharpFile(string sourceRoot, string file)
    {
        var root = Path.GetFullPath(sourceRoot);
        if (CommentAnchorResolver.RelativeSourcePath(file, root) is not { } relative)
        {
            return CSharpAnchorResolver.ResolveFile(root, file);
        }
        var direct = Path.GetFullPath(Path.Combine(root, relative));
        if (File.Exists(direct) && !Helpers.PathSafety.HasReparsePointOnPath(direct, root))
        {
            return direct;
        }
        if (relative.Contains('\\'))
        {
            return null;
        }
        var matches = Directory.EnumerateFiles(root, "*.cs",
                new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false })
            .Where(path => !CommentAnchorResolver.IsSkipped(root, path) && Path.GetFileName(path).Equals(relative, StringComparison.OrdinalIgnoreCase))
            .Take(2).ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }

    /// <summary>
    /// An offline <c>--file --name</c> comment names one declaration when the file has exactly one element with that
    /// x:Name, so it gets the same authored identity (and line) a live capture of that element would.
    /// </summary>
    internal static void CaptureNamedDeclaration(Comment comment, string sourceRoot)
    {
        var anchor = comment.Anchor;
        try
        {
            if (CommentAnchorResolver.ResolveKnownSourcePath(sourceRoot, anchor) is not string path)
            {
                return;
            }
            var matches = CommentAuthoredIdentity.Read(path, sourceRoot)
                .Where(item => CommentAuthoredIdentity.Name(item.Element) == anchor.Identity.Name &&
                    CommentAuthoredIdentity.MatchesType(item.Element, anchor.Identity.Type))
                .Take(2).ToArray();
            if (matches is not [var declaration])
            {
                return;
            }
            var authored = CommentAuthoredIdentity.Capture(sourceRoot, Path.GetRelativePath(sourceRoot, path),
                declaration, declaration.Text, uniqueInstance: false);
            authored.UniquenessReason = "unique x:Name in file";
            anchor.Authored = authored;
            anchor.Templated |= authored.Templated;
            anchor.Line = declaration.Line;
            anchor.Column = declaration.Column;
            anchor.Identity.Type ??= declaration.Element.Name.LocalName;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Xml.XmlException)
        {
            // Unreadable source leaves the comment as authored: a weak, searchable anchor.
        }
    }

    /// <summary>
    /// Resolves <c>--app</c> (a pid, or a process name with/without <c>.exe</c>) to a single pid. Errors when a
    /// name matches zero or more than one process, so a comment is never captured from the wrong app.
    /// </summary>
    internal static bool TryResolvePid(IUiTargetResolver resolver, string app, CancellationToken cancellationToken, out uint pid, out string? error)
    {
        pid = 0;
        error = null;
        try
        {
            var target = resolver.ResolveProcessAsync(app, cancellationToken).GetAwaiter().GetResult();
            if (target.ProcessId <= 0)
            {
                error = $"No process was resolved for '{app}'.";
                return false;
            }
            pid = (uint)target.ProcessId;
            return true;
        }
        catch (Exception ex) when (ex is AppNotFoundException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            error = ex.Message;
            return false;
        }
    }

    internal static bool TryParseBounds(string? s, out CommentBounds? bounds)
    {
        bounds = null;
        if (string.IsNullOrWhiteSpace(s))
        {
            return true;
        }

        var parts = s.Split(',');
        if (parts.Length != 4)
        {
            return false;
        }

        var values = new double[4];
        for (var i = 0; i < 4; i++)
        {
            if (!double.TryParse(parts[i].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out values[i]))
            {
                return false;
            }
        }

        bounds = new CommentBounds { X = values[0], Y = values[1], W = values[2], H = values[3] };
        return true;
    }

    internal static int Fail(IAnsiConsole ansiConsole, bool json, string message)
    {
        if (json)
        {
            var payload = new CommentResultPayload { Ok = false, Error = message };
            ansiConsole.Profile.Out.Writer.WriteLine(JsonSerializer.Serialize(payload, CommentsJsonContext.Output.CommentResultPayload));
        }
        else
        {
            DevToolsRender.WriteMarkupLine(ansiConsole, $"[red]Error:[/] {Markup.Escape(message)}");
        }

        return 1;
    }
}
