// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Collections.Immutable;
using System.Reflection;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Emit;
using Microsoft.CodeAnalysis.Host.Mef;
using Microsoft.CodeAnalysis.Text;
using WinApp.HotReload.Protocol;

namespace WinApp.HotReload;

/// <summary>
/// Engine B: a Roslyn workspace of the app and the class libraries it runs, as they were built, and the SDK's hot
/// reload service (<see cref="HotReloadApi"/>)
/// to turn each save into one .NET update, which the agent in the app applies. It owns the baseline the running app was
/// built from, skips saves that change no code, and decides restarts by diagnostic ID.
/// </summary>
internal sealed class RoslynEngine : ICSharpEngine
{
    // CoreCLR can't add an explicit interface implementation to a loaded type, so it doesn't advertise this. A type
    // that is new in the update (an iterator's state machine) takes one fine, so it is offered on a retry.
    private const string ExplicitInterfaceCapability = "AddExplicitInterfaceImplementation";
    internal const string RestartsTheApp = "; it takes effect when the app restarts";

    private readonly ProjectGraph _graph;
    private readonly AgentClient _agent;
    private readonly string _baseDirectory;
    private readonly AdhocWorkspace _workspace;
    private readonly ProjectId _projectId;
    private HotReloadApi _api = null!;
    private Solution _solution;
    private Solution _committed;
    private readonly Dictionary<string, string> _pendingGenerated = new(StringComparer.OrdinalIgnoreCase);
    private bool _offerExplicitInterfaces;

    internal RoslynEngine(ProjectGraph graph, AgentClient agent, string baseDirectory, AdhocWorkspace workspace, ProjectId projectId, Solution solution)
    {
        _graph = graph;
        _agent = agent;
        _baseDirectory = baseDirectory;
        _workspace = workspace;
        _projectId = projectId;
        _solution = _committed = solution;
    }

    /// <param name="capabilities">What the app's runtime can apply, from the agent.</param>
    /// <param name="baselineDirectory">Where to keep a copy of the assembly the app runs.</param>
    public static async Task<RoslynEngine> CreateAsync(ProjectGraph graph, AgentClient agent, string capabilities, string baseDirectory,
        string baselineDirectory, CancellationToken cancellationToken)
    {
        var host = MefHostServices.Create(MefHostServices.DefaultAssemblies.Concat(HotReloadApi.FeatureAssemblies.Select(Assembly.Load)));
        var workspace = new AdhocWorkspace(host);
        var info = graph.CreateProjectInfo(workspace, graph.CompilerArguments());
        info = info.WithCompilationOutputInfo(info.CompilationOutputInfo.WithAssemblyPath(SnapshotBaseline(info.CompilationOutputInfo.AssemblyPath!, baselineDirectory)))
            .WithDocuments(info.Documents.Select(document => AsBuilt(document, graph)));
        var solution = AddLibraries(workspace.AddProject(info).Solution, workspace, graph, baseDirectory, baselineDirectory);
        var engine = new RoslynEngine(graph, agent, baseDirectory, workspace, info.Id, solution);
        var offered = capabilities.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToImmutableArray();
        engine._api = new HotReloadApi(solution, [info.Id], () => engine._offerExplicitInterfaces ? offered.Add(ExplicitInterfaceCapability) : offered);
        await engine._api.StartAsync(solution, cancellationToken).ConfigureAwait(false);
        // The first save would otherwise pay for compiling the whole app; do it while nobody waits.
        engine._warmUp = Task.Run(async () =>
        {
            try
            {
                (await engine.Project.GetCompilationAsync(cancellationToken).ConfigureAwait(false))?.GetDiagnostics(cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // The first save compiles again and reports what went wrong.
            }
        }, cancellationToken);
        engine._editWarmUp = engine._warmUp.ContinueWith(_ => engine.WarmUpFirstEditAsync(graph.ProjectDirectory, cancellationToken), cancellationToken,
            TaskContinuationOptions.None, TaskScheduler.Default).Unwrap();
        return engine;
    }

    /// <summary>
    /// Adds each referenced project whose assembly the app loads from its folder (the same module ID as that build's
    /// output), from its own recorded compile, and makes the projects that reference it use it instead of its assembly.
    /// A save in it is then compiled against everything that uses it, and applied to its module.
    /// </summary>
    private static Solution AddLibraries(Solution solution, Workspace workspace, ProjectGraph graph, string baseDirectory, string baselineDirectory)
    {
        var libraries = new List<ProjectInfo>();
        foreach (var build in graph.LibraryBuilds)
        {
            var info = graph.CreateProjectInfo(workspace, build.CompilerArguments(), build.ProjectFile);
            var assembly = info.CompilationOutputInfo.AssemblyPath!;
            if (ModuleId(assembly) is not { } id || ModuleId(Path.Combine(baseDirectory, Path.GetFileName(assembly))) != id)
            {
                continue;
            }
            var baseline = SnapshotBaseline(assembly, Path.Combine(baselineDirectory, Path.GetFileName(build.Capture)));
            libraries.Add(info.WithCompilationOutputInfo(info.CompilationOutputInfo.WithAssemblyPath(baseline))
                .WithDocuments(info.Documents.Select(document => AsBuilt(document, graph))));
        }
        solution = libraries.Aggregate(solution, (s, library) => s.AddProject(library));
        var byName = libraries.ToDictionary(p => p.AssemblyName, p => p.Id, StringComparer.OrdinalIgnoreCase);
        foreach (var project in solution.Projects.ToList())
        {
            var built = project.MetadataReferences.OfType<PortableExecutableReference>()
                .Where(r => byName.TryGetValue(Path.GetFileNameWithoutExtension(r.FilePath!), out var library) && library != project.Id).ToList();
            solution = solution.WithProjectMetadataReferences(project.Id, project.MetadataReferences.Except(built))
                .WithProjectReferences(project.Id, built.Select(r => new ProjectReference(byName[Path.GetFileNameWithoutExtension(r.FilePath!)])));
        }
        return solution;
    }

    private static Guid? ModuleId(string assembly)
    {
        if (!File.Exists(assembly))
        {
            return null;
        }
        using var stream = new FileStream(assembly, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new System.Reflection.PortableExecutable.PEReader(stream);
        var metadata = System.Reflection.Metadata.PEReaderExtensions.GetMetadataReader(reader);
        return metadata.GetGuid(metadata.GetModuleDefinition().Mvid);
    }

    /// <summary>The loaded project a file belongs to: the app's, a library's, or null for a library that isn't loaded.</summary>
    private Project? ProjectOf(string path) => _graph.LibraryOf(path) is { } library
        ? _solution.Projects.FirstOrDefault(p => SamePath(p.FilePath, library))
        : Project;

    /// <summary>Set by the first save: the warm-up of the first edit doesn't start any more, so that save doesn't wait for it.</summary>
    private volatile bool _saved;

    private Task _editWarmUp = Task.CompletedTask;

    /// <summary>
    /// The first C# change that isn't only a method body would otherwise pay for .NET's edit-and-continue analysis and
    /// the first type image for the XAML compiler (0.8 s together). Both are done here, unless a save came first: the
    /// update, a method added to one of the app's classes in a copy of the app, is discarded; the app never gets it.
    /// </summary>
    private async Task WarmUpFirstEditAsync(string projectDirectory, CancellationToken cancellationToken)
    {
        try
        {
            var compilation = (await Project.GetCompilationAsync(cancellationToken).ConfigureAwait(false))!;
            if (_saved)
            {
                return;
            }
            compilation.Emit(Stream.Null, options: new EmitOptions(metadataOnly: true, includePrivateMembers: true), cancellationToken: cancellationToken);
            if (_saved)
            {
                return;
            }
            var copy = _solution.AddDocument(DocumentId.CreateNewId(_projectId), "WinAppHotReloadWarmUp.cs",
                SourceText.From(WarmUpEdit(compilation, IsUserFile, cancellationToken), Encoding.UTF8),
                filePath: Path.Combine(projectDirectory, "obj", "WinAppHotReloadWarmUp.cs"));
            try
            {
                await _api.GetUpdatesAsync(copy, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                _api.Discard();
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Only a warm-up: the first change pays for it instead.
        }
    }

    /// <summary>
    /// The warm-up's edit: a method added to the first partial class of the app's own code (a page's code-behind, say),
    /// the way a new event handler is; a new class when there's none.
    /// </summary>
    internal static string WarmUpEdit(Compilation compilation, Func<string?, bool> isUserFile, CancellationToken cancellationToken)
    {
        foreach (var tree in compilation.SyntaxTrees.Where(t => isUserFile(t.FilePath)))
        {
            var partial = tree.GetRoot(cancellationToken).DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.ClassDeclarationSyntax>()
                .FirstOrDefault(c => c.Parent is Microsoft.CodeAnalysis.CSharp.Syntax.BaseNamespaceDeclarationSyntax or Microsoft.CodeAnalysis.CSharp.Syntax.CompilationUnitSyntax &&
                    c.TypeParameterList is null && c.Modifiers.Any(m => m.ValueText == "partial") && !c.Modifiers.Any(m => m.ValueText == "static"));
            if (partial is not null && compilation.GetSemanticModel(tree).GetDeclaredSymbol(partial, cancellationToken) is { } type)
            {
                var body = $"partial class {type.Name} {{ private static int WinAppHotReloadWarmUp() => 1; }}";
                return type.ContainingNamespace.IsGlobalNamespace ? body : $"namespace {type.ContainingNamespace.ToDisplayString()} {{ {body} }}";
            }
        }
        return "internal static class WinAppHotReloadWarmUp { internal static int Value() => 1; }";
    }

    private Task _warmUp = Task.CompletedTask;

    private readonly FirstUse _firstUse = new();

    private Project Project => _solution.GetProject(_projectId)!;

    public async Task<CSharpResult> ApplyAsync(CSharpChange change, CancellationToken cancellationToken)
    {
        await _warmUp.ConfigureAwait(false);
        _saved = true;
        // A warm-up already computing its update finishes (and discards it) before this one starts.
        await _editWarmUp.ConfigureAwait(false);
        var referencesChanged = false;
        // The saved code first: every check below (a removed reference still in use) is about the files as saved.
        if (await UpdateDocumentsAsync(change.Files.Where(f => f.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)), cancellationToken).ConfigureAwait(false) is { } notLoaded)
        {
            _solution = _committed;
            return CSharpResult.Restart(notLoaded);
        }
        if (change.Files.Any(f => string.Equals(f, _graph.ProjectFile, StringComparison.OrdinalIgnoreCase)))
        {
            var (problem, changed) = await RefreshReferencesAsync(cancellationToken).ConfigureAwait(false);
            if (problem is not null)
            {
                return problem;
            }
            referencesChanged = changed;
        }
        var generatedOnly = _solution == _committed && change.Files.Count == 0 && change.Generated.Count > 0;
        foreach (var (path, text) in change.Generated.Concat(_pendingGenerated).DistinctBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase))
        {
            // A library's XAML compiler writes into the library's obj folder: its code goes to the library's project.
            if (ProjectOf(path) is not { } owner)
            {
                _solution = _committed;
                return CSharpResult.Restart($"{Path.GetRelativePath(_graph.ProjectDirectory, path)}: its project isn't the one the running app loaded; it takes effect when the app restarts");
            }
            _solution = owner.Documents.FirstOrDefault(d => SamePath(d.FilePath, path)) is { } existing
                ? await SavedText.ApplyAsync(_solution, existing.Id, text, cancellationToken).ConfigureAwait(false)
                : _solution.AddDocument(DocumentId.CreateNewId(owner.Id), Path.GetFileName(path), SavedText.From(text), filePath: path);
        }

        // A literal XAML edit often changes only generated checksums. Keep the latest text per file for the
        // next real update, not a chain of Roslyn snapshots. Check before initializers request a compilation.
        if (generatedOnly && await OnlyTriviaChangedAsync(_solution.GetChanges(_committed).GetProjectChanges(), cancellationToken).ConfigureAwait(false))
        {
            foreach (var (path, text) in change.Generated)
            {
                _pendingGenerated[path] = text;
            }
            _solution = _committed;
            return new CSharpResult(CSharpOutcome.Unchanged);
        }
        _pendingGenerated.Clear();

        if (await KeepRemovedFieldsAsync(cancellationToken).ConfigureAwait(false) is { } keptRestart)
        {
            _solution = _committed;
            return CSharpResult.Restart(keptRestart);
        }

        var (initializerRestart, initializers) = await InitializersAsync(change.Files, cancellationToken).ConfigureAwait(false);
        if (initializerRestart is not null)
        {
            return CSharpResult.Restart(initializerRestart);
        }
        (_solution, var firstUseRestart) = await _firstUse.GuardAsync(_solution, _committed, cancellationToken).ConfigureAwait(false);
        if (firstUseRestart is not null)
        {
            _solution = _committed;
            return CSharpResult.Restart(firstUseRestart);
        }

        var updates = await UpdatesAsync(cancellationToken).ConfigureAwait(false);
        if (updates is { Errors.Count: > 0 } && updates.Errors.All(d => d.Id == "CS9346"))
        {
            _api.Discard();
            _offerExplicitInterfaces = true;
            _api.CapabilitiesChanged();
            try
            {
                updates = await UpdatesAsync(cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                _offerExplicitInterfaces = false;
                _api.CapabilitiesChanged();
            }
        }

        if (updates is null || (updates.Errors.Count == 0 && updates.RudeEdits.Count == 0 && !updates.NeedsRestart && updates.Updates.Count == 0))
        {
            // Nothing that runs changed (a comment, whitespace), or only the references did. An empty update is
            // discarded, never committed: committing one sets up the crash UpdatesAsync describes.
            if (updates is not null)
            {
                _api.Discard();
            }
            else
            {
                // Roslyn keeps every edit since the solution's last compilation (each old text and tree) until one is
                // built: without this, saves that only change generated code's checksum line would keep them all.
                await Project.GetCompilationAsync(cancellationToken).ConfigureAwait(false);
            }
            _committed = _solution;
            return referencesChanged ? new CSharpResult(CSharpOutcome.Applied) : new CSharpResult(CSharpOutcome.Unchanged);
        }
        // Errors the runtime raises (ENC IDs) mean the code is valid but can't go into the running app.
        var restartErrors = updates.Errors.Where(d => d.Id.StartsWith("ENC", StringComparison.Ordinal)).ToList();
        if (updates.Errors.Count > restartErrors.Count)
        {
            _api.Discard();
            return CSharpResult.Error(string.Join(Environment.NewLine + "  ", updates.Errors.Except(restartErrors).Take(3).Select(Format)));
        }
        if (restartErrors.Count > 0 || updates.RudeEdits.Count > 0 || updates.NeedsRestart)
        {
            _api.Discard();
            // Back to what the app runs: a later save without the rude edit's files (WatchLoop holds them) can still apply.
            _solution = _committed;
            // A change in code a source generator writes (outside the project, or a whole generated class) is named by the saved files.
            return CSharpResult.Restart(restartErrors.Concat(updates.RudeEdits).Select(d => d.Location.GetLineSpan().Path is { Length: > 0 } path && InAProject(path) || change.Files.Count == 0 ? Format(d)
                : $"{string.Join(", ", change.Files.Select(p => Path.GetRelativePath(_graph.ProjectDirectory, p)))}: {d.Id}: {d.GetMessage(System.Globalization.CultureInfo.CurrentUICulture)}")
                .FirstOrDefault() ?? "the change can't be applied to the running app");
        }
        if (await StaleCallerAsync(cancellationToken).ConfigureAwait(false) is { } stale)
        {
            _api.Discard();
            return stale;
        }
        var notes = await NotesAsync([.. initializers.Select(i => i.Field)], cancellationToken).ConfigureAwait(false);
        if (notes.FirstOrDefault(n => n.EndsWith(RestartsTheApp, StringComparison.Ordinal)) is { } restart)
        {
            _api.Discard();
            return CSharpResult.Restart(restart);
        }

        HotReloadResponse response;
        try
        {
            response = await _agent.SendAsync(new HotReloadRequest
            {
                Op = "apply",
                Deltas = Payloads(updates),
                Initializers = [.. initializers.Select(i => i.Method)],
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (IOException ex)
        {
            _api.Discard();
            return CSharpResult.Restart("lost the connection to the app: " + ex.Message);
        }
        if (!response.Ok)
        {
            _api.Discard();
            return response.Error == HotReloadResponse.UiThreadBusy ? CSharpResult.Error(response.Error) : CSharpResult.Restart("the app couldn't apply the update: " + response.Error);
        }
        _api.Commit();
        _committed = _solution;
        _firstUse.Accept(_committed);
        return new CSharpResult(CSharpOutcome.Applied, notes.Count > 0 ? string.Join(Environment.NewLine, notes) : null, response.UpdatedTypes);
    }

    private static List<DeltaPayload> Payloads(ApiUpdates updates) =>
        [.. updates.Updates.Select(u => new DeltaPayload { ModuleId = u.ModuleId, Metadata = u.Metadata, IL = u.IL, Pdb = u.Pdb, UpdatedTypes = u.UpdatedTypes })];

    /// <param name="Field">The field it sets up (its display name).</param>
    /// <param name="Method">The hidden method that does, as the app finds it: the type's metadata name, a dot, the method's name.</param>
    private sealed record Initializer(string Field, string Method);

    private int _initializerCount;

    /// <summary>
    /// A new static field on a class the running app already has keeps its default value, because the class's static
    /// initializer already ran. A DependencyProperty's registration (or a constant object a source generator caches,
    /// such as CommunityToolkit.Mvvm's PropertyChangedEventArgs) is set up once in the app instead, the way the class
    /// would have when it first loaded: this update adds a hidden method that assigns the field its own initializer
    /// (<see cref="InitializerDocument"/>), and the agent calls it. The method stays: a lambda callback it registered
    /// lives in it, and later updates never compile it again. A registration that reads the app's own state, or that
    /// can't be written that way, restarts. Other new static fields keep the note that they start at their default.
    /// </summary>
    private async Task<(string? Restart, List<Initializer> Initializers)> InitializersAsync(IReadOnlyList<string> files, CancellationToken cancellationToken)
    {
        // A hidden method from a save that wasn't applied (an error, a restart) is made again from the files as they are now.
        foreach (var id in _solution.Projects.SelectMany(p => p.Documents).Where(d => IsInitializer(d.FilePath) && _committed.GetDocument(d.Id) is null).Select(d => d.Id).ToList())
        {
            _solution = _solution.RemoveDocument(id);
        }
        var initializers = new List<Initializer>();
        foreach (var changes in _solution.GetChanges(_committed).GetProjectChanges().ToList())
        {
            var (restart, found) = await InitializersAsync(files, changes.OldProject, changes.ProjectId, cancellationToken).ConfigureAwait(false);
            if (restart is not null)
            {
                return (restart, []);
            }
            initializers.AddRange(found);
        }
        return (null, initializers);
    }

    private async Task<(string? Restart, List<Initializer> Initializers)> InitializersAsync(IReadOnlyList<string> files, Project oldProject, ProjectId projectId,
        CancellationToken cancellationToken)
    {
        // The project as this method adds hidden code to it.
        Project Current() => _solution.GetProject(projectId)!;
        var changes = Current().GetChanges(oldProject);
        if (!changes.GetChangedDocuments().Any() && !changes.GetAddedDocuments().Any())
        {
            return (null, []);
        }
        var before = (await oldProject.GetCompilationAsync(cancellationToken).ConfigureAwait(false))!;
        var after = (await Current().GetCompilationAsync(cancellationToken).ConfigureAwait(false))!;
        var dependencyProperty = after.GetTypeByMetadataName("Microsoft.UI.Xaml.DependencyProperty");
        var saved = new List<SyntaxTree>();
        foreach (var id in changes.GetChangedDocuments().Concat(changes.GetAddedDocuments()))
        {
            saved.Add((await Current().GetDocument(id)!.GetSyntaxTreeAsync(cancellationToken).ConfigureAwait(false))!);
        }
        var added = new List<(string Path, IFieldSymbol Field, string Why)>();
        foreach (var tree in saved.Concat(ChangedGeneratedTrees(oldProject, Current(), before, after)))
        {
            var model = after.GetSemanticModel(tree);
            var generated = !saved.Contains(tree);
            foreach (var declarator in tree.GetRoot(cancellationToken).DescendantNodes().OfType<VariableDeclaratorSyntax>().Where(v => v.Initializer is not null))
            {
                if (model.GetDeclaredSymbol(declarator, cancellationToken) is not IFieldSymbol { IsStatic: true, IsConst: false } field ||
                    before.GetTypeByMetadataName(MetadataName(field.ContainingType)) is not { } existing || !existing.GetMembers(field.Name).IsEmpty ||
                    (!generated && !SymbolEqualityComparer.Default.Equals(field.Type, dependencyProperty)) ||
                    // Code that doesn't compile is the update's error to report.
                    model.GetDiagnostics(declarator.Span, cancellationToken).Any(d => d.Severity == DiagnosticSeverity.Error))
                {
                    continue;
                }
                var value = declarator.Initializer!.Value;
                var why = generated
                    ? $"{string.Join(", ", files.Select(p => Path.GetRelativePath(_graph.ProjectDirectory, p)))}: the code {Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(tree.FilePath)))} " +
                        $"writes for this change adds a static value ({field.ContainingType.Name}.{field.Name}) the running app can't set up{RestartsTheApp}"
                    : $"{field.ContainingType.Name}.{field.Name} is a new DependencyProperty{RestartsTheApp}";
                var plain = generated || (model.GetSymbolInfo(value, cancellationToken).Symbol is IMethodSymbol { Name: "Register" or "RegisterAttached" } register &&
                    SymbolEqualityComparer.Default.Equals(register.ContainingType, dependencyProperty));
                if (!plain || ReadsAppState(value, model, after.Assembly, cancellationToken))
                {
                    return (why, []);
                }
                var name = $"WinAppHotReloadInit{++_initializerCount}";
                var path = Path.Combine(Path.GetDirectoryName(Current().FilePath)!, "obj", name + ".cs");
                _solution = _solution.AddDocument(DocumentId.CreateNewId(projectId), name + ".cs",
                    SourceText.From(InitializerDocument(declarator, field, name), Encoding.UTF8, SourceHashAlgorithm.Sha256), filePath: path);
                added.Add((path, field, why));
            }
        }
        if (added.Count == 0)
        {
            return (null, []);
        }
        var compilation = (await Current().GetCompilationAsync(cancellationToken).ConfigureAwait(false))!;
        var initializers = new List<Initializer>();
        foreach (var (path, field, why) in added)
        {
            var tree = compilation.SyntaxTrees.First(t => SamePath(t.FilePath, path));
            var model = compilation.GetSemanticModel(tree);
            if (model.GetDiagnostics(cancellationToken: cancellationToken).Any(d => d.Severity == DiagnosticSeverity.Error) ||
                model.GetDeclaredSymbol(tree.GetRoot(cancellationToken).DescendantNodes().OfType<MethodDeclarationSyntax>().Single(), cancellationToken) is not { } method)
            {
                // A class that isn't partial, a generic one, or a callback the hidden code can't reach.
                return (why, []);
            }
            initializers.Add(new Initializer(field.ToDisplayString(), $"{MetadataName(method.ContainingType)}.{method.Name}"));
        }
        return (null, initializers);
    }

    /// <summary>
    /// The hidden code that sets up a new static field: its own initializer, with the usings and namespaces around
    /// it, assigned to the field once. Inside the class when it (and any class around it) is partial and not generic,
    /// so private callbacks resolve; in a class of its own otherwise.
    /// </summary>
    internal static string InitializerDocument(VariableDeclaratorSyntax declarator, IFieldSymbol field, string name)
    {
        var inside = declarator.Ancestors().OfType<TypeDeclarationSyntax>().All(t => t.Modifiers.Any(SyntaxKind.PartialKeyword) && t.TypeParameterList is null);
        var open = new StringBuilder();
        var close = new StringBuilder();
        foreach (var node in declarator.Ancestors().Reverse())
        {
            switch (node)
            {
                case CompilationUnitSyntax unit:
                    // Global usings apply to it already.
                    open.Append("#pragma warning disable\n").AppendJoin('\n', unit.Usings.Where(u => u.GlobalKeyword.IsKind(SyntaxKind.None))).Append('\n');
                    break;
                case BaseNamespaceDeclarationSyntax space:
                    open.Append($"namespace {space.Name}\n{{\n").AppendJoin('\n', space.Usings).Append('\n');
                    close.Append("}\n");
                    break;
                case TypeDeclarationSyntax type when inside:
                    open.Append($"partial {type.Keyword.ValueText} {type.Identifier.ValueText}\n{{\n");
                    close.Append("}\n");
                    break;
            }
        }
        if (!inside)
        {
            open.Append($"static class {name}Type\n{{\n");
            close.Append("}\n");
        }
        var target = $"{field.ContainingType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)}.{field.Name}";
        return $"{open}private static void {name}() => global::System.Runtime.CompilerServices.Unsafe.AsRef(in {target}) = {declarator.Initializer!.Value};\n{close}";
    }

    /// <summary>
    /// Whether evaluating <paramref name="value"/> now reads or runs the app's own code (a field, a property, a method
    /// or a constructor), whose state may not be what it was when the app started. Callbacks it only names, nameof and
    /// lambdas don't run now.
    /// </summary>
    private static bool ReadsAppState(ExpressionSyntax value, SemanticModel model, IAssemblySymbol app, CancellationToken cancellationToken) =>
        value.DescendantNodesAndSelf(n => n is not (AnonymousFunctionExpressionSyntax or InvocationExpressionSyntax { Expression: IdentifierNameSyntax { Identifier.ValueText: "nameof" } }))
            .OfType<ExpressionSyntax>().Any(n => model.GetSymbolInfo(n, cancellationToken).Symbol is { } symbol && SymbolEqualityComparer.Default.Equals(symbol.ContainingAssembly, app) &&
                (symbol is IFieldSymbol { IsConst: false } or IPropertySymbol || n is InvocationExpressionSyntax or BaseObjectCreationExpressionSyntax));

    private static bool IsInitializer(string? path) => Path.GetFileName(path)?.StartsWith("WinAppHotReloadInit", StringComparison.Ordinal) == true;

    /// <summary>The XAML compiler's code: a .g.cs in a project's obj folder.</summary>
    private static bool IsXamlCode(string? path) => path is not null && path.EndsWith(".g.cs", StringComparison.OrdinalIgnoreCase) &&
        path.Split(Path.DirectorySeparatorChar).Contains("obj", StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// After a save changed the XAML compiler's code: what it no longer declares stays in the running app, put back in
    /// its generated file (<see cref="KeptMembers"/>); a later save that declares it again takes it back. Returns why
    /// the save restarts when something can't be kept.
    /// </summary>
    private async Task<string?> KeepRemovedFieldsAsync(CancellationToken cancellationToken)
    {
        foreach (var changes in _solution.GetChanges(_committed).GetProjectChanges().ToList())
        {
            if (!changes.GetChangedDocuments().Concat(changes.GetAddedDocuments()).Any(id => IsXamlCode(_solution.GetDocument(id)!.FilePath)))
            {
                continue;
            }
            var project = _solution.GetProject(changes.ProjectId)!;
            var (texts, restart) = KeptMembers.Texts((await changes.OldProject.GetCompilationAsync(cancellationToken).ConfigureAwait(false))!,
                (await project.GetCompilationAsync(cancellationToken).ConfigureAwait(false))!, IsXamlCode);
            if (restart is not null)
            {
                return restart;
            }
            foreach (var (path, text) in texts ?? [])
            {
                _solution = await SavedText.ApplyAsync(_solution, project.Documents.First(d => SamePath(d.FilePath, path)).Id, text, cancellationToken).ConfigureAwait(false);
            }
        }
        return null;
    }

    /// <summary>The name .NET knows a type by (Outer+Inner), which <see cref="Compilation.GetTypeByMetadataName"/> takes.</summary>
    private static string MetadataName(INamedTypeSymbol type) => KeptMembers.MetadataName(type);

    /// <summary>Source generators' output that changed in this save (it isn't a document of the project).</summary>
    private static IEnumerable<SyntaxTree> ChangedGeneratedTrees(Project oldProject, Project project, Compilation before, Compilation after)
    {
        var generated = before.SyntaxTrees.Where(t => oldProject.Documents.All(d => !SamePath(d.FilePath, t.FilePath))).GroupBy(t => t.FilePath).ToDictionary(g => g.Key, g => g.First());
        return after.SyntaxTrees.Where(t => project.Documents.All(d => !SamePath(d.FilePath, t.FilePath)) &&
            (!generated.TryGetValue(t.FilePath, out var old) || (!ReferenceEquals(old, t) && old.ToString() != t.ToString())));
    }

    /// <summary>
    /// A method whose signature changed (or that was removed) is replaced in the running app by one that throws, and
    /// .NET only recompiles the files saved. A caller in another file would still call the old one, so it restarts,
    /// or, when the caller no longer compiles, it's the build error.
    /// </summary>
    private async Task<CSharpResult?> StaleCallerAsync(CancellationToken cancellationToken)
    {
        var projects = _solution.GetChanges(_committed).GetProjectChanges().ToList();
        var saved = projects.SelectMany(p => p.GetChangedDocuments().Concat(p.GetRemovedDocuments())).ToHashSet();
        foreach (var changes in projects)
        {
            var oldProject = changes.OldProject;
            var before = (await oldProject.GetCompilationAsync(cancellationToken).ConfigureAwait(false))!;
            var after = (await changes.NewProject.GetCompilationAsync(cancellationToken).ConfigureAwait(false))!;
            foreach (var id in changes.GetChangedDocuments())
            {
                var tree = await oldProject.GetDocument(id)!.GetSyntaxTreeAsync(cancellationToken).ConfigureAwait(false);
                var model = before.GetSemanticModel(tree!);
                foreach (var declaration in tree!.GetRoot(cancellationToken).DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.BaseMethodDeclarationSyntax>())
                {
                    if (model.GetDeclaredSymbol(declaration, cancellationToken) is not IMethodSymbol method ||
                        DocumentationCommentId.CreateDeclarationId(method) is not { } signature ||
                        DocumentationCommentId.GetFirstSymbolForDeclarationId(signature, after) is not null)
                    {
                        continue;
                    }
                    var callers = await Microsoft.CodeAnalysis.FindSymbols.SymbolFinder.FindReferencesAsync(method, _committed, cancellationToken).ConfigureAwait(false);
                    // The hidden code that registered a DependencyProperty already ran; it isn't compiled again.
                    var outside = callers.SelectMany(r => r.Locations).Where(l => !saved.Contains(l.Document.Id) && !IsInitializer(l.Document.FilePath)).ToList();
                    if (outside.Count == 0)
                    {
                        continue;
                    }
                    var caller = outside[0];
                    var callerCompilation = (await _solution.GetProject(caller.Document.Project.Id)!.GetCompilationAsync(cancellationToken).ConfigureAwait(false))!;
                    var callerTree = callerCompilation.SyntaxTrees.FirstOrDefault(t => SamePath(t.FilePath, caller.Document.FilePath!));
                    if (callerTree is not null && callerCompilation.GetSemanticModel(callerTree).GetDiagnostics(cancellationToken: cancellationToken)
                        .FirstOrDefault(d => d.Severity == DiagnosticSeverity.Error) is { } error)
                    {
                        return CSharpResult.Error(Format(error));
                    }
                    var span = caller.Location.GetLineSpan();
                    return CSharpResult.Restart($"{Path.GetRelativePath(_graph.ProjectDirectory, span.Path)}({span.StartLinePosition.Line + 1},{span.StartLinePosition.Character + 1}): " +
                        $"calls {method.Name} as it was before this save, and .NET can't update a caller in a file that wasn't saved; it takes effect when the app restarts");
                }
            }
        }
        return null;
    }

    /// <summary>
    /// What an applied update leaves different from a restart (decision D4): code that already ran doesn't run again.
    /// A new static field keeps its default until a restart; objects that exist keep what their constructor did.
    /// </summary>
    private async Task<List<string>> NotesAsync(HashSet<string> initialized, CancellationToken cancellationToken)
    {
        var notes = new List<string>();
        foreach (var changes in _solution.GetChanges(_committed).GetProjectChanges())
        {
            notes.AddRange(await NotesAsync(initialized, changes.OldProject, changes.NewProject, cancellationToken).ConfigureAwait(false));
        }
        return [.. notes.Distinct()];
    }

    internal async Task<List<string>> NotesAsync(HashSet<string> initialized, Project oldProject, Project project, CancellationToken cancellationToken)
    {
        var notes = new List<string>();
        var before = (await oldProject.GetCompilationAsync(cancellationToken).ConfigureAwait(false))!;
        var after = (await project.GetCompilationAsync(cancellationToken).ConfigureAwait(false))!;
        foreach (var id in project.GetChanges(oldProject).GetChangedDocuments())
        {
            var oldTree = (await oldProject.GetDocument(id)!.GetSyntaxTreeAsync(cancellationToken).ConfigureAwait(false))!;
            var newTree = (await project.GetDocument(id)!.GetSyntaxTreeAsync(cancellationToken).ConfigureAwait(false))!;
            var model = after.GetSemanticModel(newTree);
            foreach (var type in newTree.GetRoot(cancellationToken).DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.TypeDeclarationSyntax>())
            {
                if (model.GetDeclaredSymbol(type, cancellationToken) is not INamedTypeSymbol symbol ||
                    before.GetTypeByMetadataName(symbol.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat).Replace("global::", "")) is not { } existing)
                {
                    continue;
                }
                foreach (var member in symbol.GetMembers().Where(m => m is IFieldSymbol { IsConst: false, IsImplicitlyDeclared: false } or IPropertySymbol && !FirstUse.IsMarker(m)))
                {
                    // A new field or auto-property, or an existing one whose initializer changed: objects that exist don't run it.
                    var old = existing.GetMembers(member.Name).FirstOrDefault(m => m.Kind == member.Kind);
                    if (Initializer(member) is { } initializer && (old is null || Initializer(old) != initializer) && !initialized.Contains(member.ToDisplayString()))
                    {
                        var value = old is null ? "starts at its default" : "keeps its old value";
                        // A new object-typed member is null in a service or view model the app already made, and code reading it
                        // then crashes the app (T1-002). A page or UserControl on screen is made again; a null string shows as empty.
                        var memberType = (member as IFieldSymbol)?.Type ?? ((IPropertySymbol)member).Type;
                        notes.Add(old is null && _firstUse.Has(member)
                            ? $"{symbol.Name}.{member.Name} is new: objects that already exist set it up the first time they use it"
                            : old is null && !member.IsStatic && memberType is { IsReferenceType: true, SpecialType: not SpecialType.System_String } &&
                            initializer is not ("null" or "null!" or "default" or "default!") && !IsUi(symbol)
                            ? $"{symbol.Name}.{member.Name} is new, and objects that already exist would have it null{RestartsTheApp}"
                            : member.IsStatic
                            ? $"{symbol.Name}.{member.Name} {value} until the app restarts (its initializer runs when the class first loads)"
                            : $"{symbol.Name}.{member.Name} {value} in objects created before this save");
                    }
                }
                var oldType = oldTree.GetRoot(cancellationToken).DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.TypeDeclarationSyntax>()
                    .FirstOrDefault(t => t.Identifier.ValueText == type.Identifier.ValueText);
                var oldConstructors = oldType?.Members.OfType<Microsoft.CodeAnalysis.CSharp.Syntax.ConstructorDeclarationSyntax>().ToList() ?? [];
                foreach (var constructor in oldType is null ? [] : type.Members.OfType<Microsoft.CodeAnalysis.CSharp.Syntax.ConstructorDeclarationSyntax>()
                    .Where(c => !oldConstructors.Any(o => Microsoft.CodeAnalysis.CSharp.SyntaxFactory.AreEquivalent(o, c))))
                {
                    // Members this save adds and only the constructor sets (a chart's series): name them, they stay empty.
                    var unset = constructor.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.AssignmentExpressionSyntax>()
                        .Select(a => model.GetSymbolInfo(a.Left, cancellationToken).Symbol)
                        .Where(m => m is IFieldSymbol or IPropertySymbol && SymbolEqualityComparer.Default.Equals(m.ContainingType, symbol) && existing.GetMembers(m.Name).IsEmpty)
                        .Select(m => m!.Name).Distinct().ToList();
                    notes.Add(constructor.Modifiers.Any(m => m.ValueText == "static")
                        ? $"{symbol.Name}'s static constructor changed: it already ran, and runs again when the app restarts"
                        : unset.Count > 0
                        ? $"{symbol.Name}.{string.Join($", {symbol.Name}.", unset)} {(unset.Count == 1 ? "is" : "are")} new and set in its constructor, which objects created " +
                          "before this save don't run again: there, and in what shows them, they stay empty until the app restarts (press R or Ctrl+R)"
                        : $"{symbol.Name}'s constructor changed: objects created before this save don't run it again");
                }
                // A constructor whose parameters changed is deleted from the running app, but a DI container's cached factory still calls it.
                var constructors = symbol.InstanceConstructors.Select(DocumentationCommentId.CreateDeclarationId).ToHashSet();
                if (existing.InstanceConstructors.Any(c => !constructors.Contains(DocumentationCommentId.CreateDeclarationId(c))))
                {
                    notes.Add($"the constructor of {symbol.Name} changed; objects a DI container builds would still use the old one{RestartsTheApp}");
                }
            }
        }
        // Code a source generator writes isn't a changed document.
        var generated = before.SyntaxTrees.GroupBy(t => t.FilePath).ToDictionary(g => g.Key, g => g.First());
        foreach (var tree in ChangedGeneratedTrees(oldProject, project, before, after))
        {
            // A member it creates on first use ("fooCommand ??= new RelayCommand(Foo, CanFoo)") made differently now: objects
            // that already created it keep the old one (a new CanExecute doesn't reach an existing command).
            var oldLazy = generated.TryGetValue(tree.FilePath, out var oldGenerated) ? Lazy(oldGenerated) : [];
            notes.AddRange(Lazy(tree).Where(p => oldLazy.TryGetValue(p.Key, out var was) && was != p.Value).Select(p => $"{p.Key} keeps its old value in objects created before this save"));
        }
        return [.. notes.Distinct()];

        Dictionary<string, string> Lazy(SyntaxTree tree) => tree.GetRoot(cancellationToken).DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.AssignmentExpressionSyntax>()
            .Where(a => a.IsKind(Microsoft.CodeAnalysis.CSharp.SyntaxKind.CoalesceAssignmentExpression))
            .Select(a => (Property: a.FirstAncestorOrSelf<Microsoft.CodeAnalysis.CSharp.Syntax.PropertyDeclarationSyntax>(), Value: a.Right.ToString()))
            .Where(p => p.Property?.Parent is Microsoft.CodeAnalysis.CSharp.Syntax.TypeDeclarationSyntax)
            .GroupBy(p => $"{((Microsoft.CodeAnalysis.CSharp.Syntax.TypeDeclarationSyntax)p.Property!.Parent!).Identifier.ValueText}.{p.Property!.Identifier.ValueText}")
            .ToDictionary(g => g.Key, g => g.First().Value);

        static bool IsUi(INamedTypeSymbol? type) => type is not null && (type.ToDisplayString() is "Microsoft.UI.Xaml.Controls.Page" or "Microsoft.UI.Xaml.Controls.UserControl" || IsUi(type.BaseType));

        string? Initializer(ISymbol member) => member.DeclaringSyntaxReferences.Select(r => r.GetSyntax(cancellationToken)).Select(s => s switch
        {
            Microsoft.CodeAnalysis.CSharp.Syntax.VariableDeclaratorSyntax v => v.Initializer?.Value.ToString(),
            Microsoft.CodeAnalysis.CSharp.Syntax.PropertyDeclarationSyntax p => p.Initializer?.Value.ToString(),
            _ => null,
        }).FirstOrDefault(i => i is not null);
    }

    public bool Has(string path, string text) => _pendingGenerated.TryGetValue(path, out var pending)
        ? pending == text
        : ProjectOf(path)?.Documents.FirstOrDefault(d => SamePath(d.FilePath, path)) is { } document && document.TryGetText(out var current) &&
            (_firstUse.Saved(path, current.ToString()) ?? current.ToString()) == text;

    public async Task<byte[]?> AppImageAsync(IReadOnlyList<string> files, CancellationToken cancellationToken, string? library = null)
    {
        await _warmUp.ConfigureAwait(false);
        // A library's image is the one the XAML compiler loads in place of its built assembly (for types just added).
        if ((library is null ? Project : _solution.Projects.FirstOrDefault(p => SamePath(p.FilePath, library))) is not { } owner)
        {
            return null;
        }
        var solution = _solution;
        foreach (var path in files.Where(File.Exists))
        {
            var text = SourceText.From(await ReadSharedAsync(path, cancellationToken).ConfigureAwait(false), Encoding.UTF8);
            solution = owner.Documents.FirstOrDefault(d => SamePath(d.FilePath, path)) is { } existing
                ? solution.WithDocumentText(existing.Id, text)
                : solution.AddDocument(DocumentId.CreateNewId(owner.Id), Path.GetFileName(path), text, filePath: path);
        }
        var project = solution.GetProject(owner.Id)!;
        // The project's own code, not the XAML compiler's (in its obj folder) or a source generator's.
        var directory = Path.GetDirectoryName(owner.FilePath)!;
        bool IsOwn(string? path) => path is not null && ProjectGraph.IsUnder(path, directory) && !ProjectGraph.IsUnder(path, Path.Combine(directory, "obj"));
        // The image is for the app's own code (x:Bind paths, handlers, types the markup uses). Each save compiles its
        // pages' generated code itself, so while the app's code and references are as they were, the last image is
        // still right: building one costs a large app a third of a second.
        var key = await ImageKeyAsync(project, IsOwn, cancellationToken).ConfigureAwait(false);
        if (_images.TryGetValue(owner.Id, out var last) && last.Key == key)
        {
            return last.Bytes;
        }
        var compilation = (await project.GetCompilationAsync(cancellationToken).ConfigureAwait(false))!;
        using var stream = new MemoryStream();
        // Private members too: x:Bind reaches the page's private fields and methods.
        var emit = compilation.Emit(stream, options: new EmitOptions(metadataOnly: true, includePrivateMembers: true), cancellationToken: cancellationToken);
        var failing = emit.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Location.SourceTree).Distinct().ToList();
        if (!emit.Success && failing.All(t => t is not null && !IsOwn(t.FilePath)))
        {
            // Only the XAML compiler's code from before this save fails (it binds to a class or property the save
            // renamed). The compiler makes it again from the markup, so the image is the app's code without it;
            // the build's old types would give the markup false errors, save after save.
            stream.SetLength(0);
            emit = compilation.RemoveSyntaxTrees(failing.OfType<SyntaxTree>()).Emit(stream, options: new EmitOptions(metadataOnly: true, includePrivateMembers: true), cancellationToken: cancellationToken);
        }
        if (!emit.Success)
        {
            return null;
        }
        _images[owner.Id] = new AppImage(key, stream.ToArray());
        return _images[owner.Id].Bytes;
    }

    private sealed record AppImage(string Key, byte[] Bytes);

    private readonly Dictionary<ProjectId, AppImage> _images = [];

    /// <summary>What the app's own code (not the XAML compiler's) and its references are, as text to compare.</summary>
    internal static async Task<string> ImageKeyAsync(Project project, Func<string?, bool> isUserFile, CancellationToken cancellationToken)
    {
        var key = new StringBuilder();
        key.Append(project.ParseOptions?.GetHashCode()).Append('|').Append(project.CompilationOptions?.GetHashCode()).Append('\n');
        foreach (var reference in project.MetadataReferences)
        {
            key.Append(reference.Display).Append('\n');
        }
        foreach (var document in project.Documents.Where(d => isUserFile(d.FilePath)).OrderBy(d => d.FilePath, StringComparer.OrdinalIgnoreCase))
        {
            var text = await document.GetTextAsync(cancellationToken).ConfigureAwait(false);
            key.Append(document.FilePath).Append(' ').Append(Convert.ToHexString([.. text.GetChecksum()])).Append('\n');
        }
        return key.ToString();
    }

    /// <summary>
    /// Brings the workspace's documents in line with the saved files. A deleted file restarts the app (Save) before it
    /// gets here, so each file keeps one document, and the update is always computed against what the app runs.
    /// Returns why the save restarts when a file belongs to a library that isn't loaded.
    /// </summary>
    private async Task<string?> UpdateDocumentsAsync(IEnumerable<string> paths, CancellationToken cancellationToken)
    {
        foreach (var path in paths.Where(File.Exists))
        {
            if (ProjectOf(path) is not { } project)
            {
                return $"{Path.GetRelativePath(_graph.ProjectDirectory, path)}: edits to {Path.GetFileNameWithoutExtension(_graph.LibraryOf(path))}, a project the app references, " +
                    "take effect when the app restarts (hot reload can't match it to the assembly the app loaded)";
            }
            var existing = project.Documents.FirstOrDefault(d => SamePath(d.FilePath, path));
            var saved = await ReadSharedAsync(path, cancellationToken).ConfigureAwait(false);
            var old = existing is null ? null : await existing.GetTextAsync(cancellationToken).ConfigureAwait(false);
            if (old is not null && (_firstUse.Saved(path, old.ToString()) ?? old.ToString()) == saved)
            {
                continue;
            }
            var folders = Path.GetRelativePath(Path.GetDirectoryName(project.FilePath)!, Path.GetDirectoryName(path)!).Split(Path.DirectorySeparatorChar).Where(f => f != ".").ToList();
            _solution = existing is null
                ? _solution.AddDocument(DocumentId.CreateNewId(project.Id), Path.GetFileName(path), SavedText.From(saved), folders, path)
                : await SavedText.ApplyAsync(_solution, existing.Id, saved, cancellationToken).ConfigureAwait(false);
        }
        return null;
    }
    /// <summary>
    /// The update for the current files, or null when nothing but comments or whitespace changed within existing
    /// lines. Such a save never reaches .NET's hot reload: a no-change update there sets up a crash in the next update
    /// of a method added this session (dotnet/roslyn#79898). It's included with the next real change instead.
    /// </summary>
    private async Task<ApiUpdates?> UpdatesAsync(CancellationToken cancellationToken)
    {
        var changes = _solution.GetChanges(_committed).GetProjectChanges().ToList();
        if (changes.Count == 0 || await OnlyTriviaChangedAsync(changes, cancellationToken).ConfigureAwait(false))
        {
            return null;
        }
        return await _api.GetUpdatesAsync(_solution, cancellationToken).ConfigureAwait(false);
    }

    internal static async Task<bool> OnlyTriviaChangedAsync(IEnumerable<ProjectChanges> changes, CancellationToken cancellationToken)
    {
        foreach (var project in changes)
        {
            if (project.GetAddedDocuments().Any() || project.GetRemovedDocuments().Any() || project.GetAddedMetadataReferences().Any() ||
                project.GetRemovedMetadataReferences().Any() || project.GetAddedAnalyzerReferences().Any() || project.GetRemovedAnalyzerReferences().Any() ||
                project.OldProject.ParseOptions != project.NewProject.ParseOptions || project.OldProject.CompilationOptions != project.NewProject.CompilationOptions ||
                // A generator's inputs: its output can change.
                project.GetChangedAdditionalDocuments().Any() || project.GetAddedAdditionalDocuments().Any() || project.GetRemovedAdditionalDocuments().Any() ||
                project.GetChangedAnalyzerConfigDocuments().Any() || project.GetAddedAnalyzerConfigDocuments().Any() || project.GetRemovedAnalyzerConfigDocuments().Any())
            {
                return false;
            }
            foreach (var id in project.GetChangedDocuments())
            {
                var before = await project.OldProject.GetDocument(id)!.GetSyntaxTreeAsync(cancellationToken).ConfigureAwait(false);
                var after = await project.NewProject.GetDocument(id)!.GetSyntaxTreeAsync(cancellationToken).ConfigureAwait(false);
                // A new line moves the code below it: its line numbers are a real update.
                if (before is null || after is null || !before.IsEquivalentTo(after, topLevel: false) ||
                    (await before.GetTextAsync(cancellationToken).ConfigureAwait(false)).Lines.Count != (await after.GetTextAsync(cancellationToken).ConfigureAwait(false)).Lines.Count)
                {
                    return false;
                }
            }
        }
        return true;
    }

    /// <summary>
    /// A project file save: new references go into the workspace and new assemblies next to the app. A reference that
    /// was removed stays (the running app keeps it loaded), but code that still uses it is an error, as in a build.
    /// </summary>
    private async Task<(CSharpResult? Problem, bool Changed)> RefreshReferencesAsync(CancellationToken cancellationToken)
    {
        var (arguments, copyLocal, restart, error) = await _graph.RefreshAsync(cancellationToken).ConfigureAwait(false);
        if (restart is not null || error is not null)
        {
            return (restart is not null ? CSharpResult.Restart(restart) : CSharpResult.Error(error!), false);
        }
        var fresh = _graph.CreateProjectInfo(_workspace, arguments!);
        var current = Project;
        // A loaded library stays a project reference, also one the app references again (loaded from its assembly in the
        // app's folder after a restart, while the project didn't reference it).
        var loaded = _solution.Projects.Where(p => p.Id != _projectId).GroupBy(p => p.AssemblyName, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().Id, StringComparer.OrdinalIgnoreCase);
        var linked = current.ProjectReferences.Select(r => r.ProjectId).ToHashSet();
        if (fresh.MetadataReferences.OfType<PortableExecutableReference>().Select(r => loaded.GetValueOrDefault(Path.GetFileNameWithoutExtension(r.FilePath!)))
            .OfType<ProjectId>().Where(id => !linked.Contains(id)).Distinct().ToList() is { Count: > 0 } relinked)
        {
            _solution = _solution.AddProjectReferences(_projectId, relinked.Select(id => new ProjectReference(id)));
            current = Project;
        }
        var libraries = _solution.Projects.Select(p => p.AssemblyName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var freshReferences = fresh.MetadataReferences.Where(r => r is not PortableExecutableReference p || !libraries.Contains(Path.GetFileNameWithoutExtension(p.FilePath!))).ToList();
        var currentPaths = current.MetadataReferences.OfType<PortableExecutableReference>().Select(r => r.FilePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var freshPaths = freshReferences.OfType<PortableExecutableReference>().Select(r => r.FilePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!freshPaths.SetEquals(currentPaths))
        {
            var removed = currentPaths.Except(freshPaths, StringComparer.OrdinalIgnoreCase).Select(Path.GetFileNameWithoutExtension).ToList();
            var without = (await current.WithMetadataReferences(freshReferences).GetCompilationAsync(cancellationToken).ConfigureAwait(false))!;
            if (removed.Count > 0 && without.GetDiagnostics(cancellationToken).FirstOrDefault(d => d.Severity == DiagnosticSeverity.Error && IsUserFile(d.Location.SourceTree?.FilePath)) is { } use)
            {
                return (CSharpResult.Error($"{Format(use)} ({Path.GetFileName(_graph.ProjectFile)} no longer references {string.Join(", ", removed)})"), false);
            }
            _solution = _solution.WithProjectMetadataReferences(_projectId, current.MetadataReferences.Concat(
                freshReferences.Where(r => r is PortableExecutableReference p && !currentPaths.Contains(p.FilePath!))));
        }
        var analyzers = current.AnalyzerReferences.Select(r => r.FullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (fresh.AnalyzerReferences.Where(r => !analyzers.Contains(r.FullPath!)).ToList() is { Count: > 0 } added)
        {
            _solution = _solution.WithProjectAnalyzerReferences(_projectId, current.AnalyzerReferences.Concat(added));
        }
        foreach (var (source, subDirectory) in copyLocal)
        {
            var destination = Path.Combine(_baseDirectory, subDirectory, Path.GetFileName(source));
            if (_baseDirectory.Length > 0 && File.Exists(source) && !File.Exists(destination))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                File.Copy(source, destination);
            }
        }
        return (null, _solution != _committed);
    }

    private bool InAProject(string path) => _solution.Projects.Any(p => ProjectGraph.IsUnder(path, Path.GetDirectoryName(p.FilePath)!));

    private bool IsUserFile(string? path) => path is not null && ProjectGraph.IsUnder(path, _graph.ProjectDirectory) &&
        !ProjectGraph.IsUnder(path, Path.Combine(_graph.ProjectDirectory, "obj"));

    private string Format(Diagnostic diagnostic)
    {
        var span = diagnostic.Location.GetLineSpan();
        var where = span.Path is { Length: > 0 } path
            ? $"{Path.GetRelativePath(_graph.ProjectDirectory, path)}({span.StartLinePosition.Line + 1},{span.StartLinePosition.Character + 1}): "
            : "";
        return $"{where}{diagnostic.Id}: {diagnostic.GetMessage(System.Globalization.CultureInfo.CurrentUICulture)}";
    }

    /// <summary>
    /// Pins a document to the text the running app was compiled from, read now: the build's copy of the sources when
    /// it has one, the file otherwise. Read lazily, a file the developer saves before the first update would already
    /// be the "before" text, and the save would look like no change.
    /// </summary>
    private static DocumentInfo AsBuilt(DocumentInfo document, ProjectGraph graph)
    {
        if (document.FilePath is not { } path)
        {
            return document;
        }
        var copy = graph.AsBuiltCopy(path);
        var source = copy is not null && File.Exists(copy) ? copy : path;
        if (!File.Exists(source))
        {
            return document;
        }
        // From the file's bytes, so the checksum matches the one the compiler recorded.
        using var stream = File.OpenRead(source);
        var text = SourceText.From(stream, checksumAlgorithm: SourceHashAlgorithm.Sha256);
        return document.WithTextLoader(TextLoader.From(TextAndVersion.Create(text, VersionStamp.Create(), path)));
    }

    /// <summary>
    /// A copy of the assembly and PDB the running app was built from: updates are computed against them, and another
    /// build (an IDE, a second terminal) may overwrite the originals in obj while the app runs.
    /// </summary>
    private static string SnapshotBaseline(string assembly, string directory)
    {
        Directory.CreateDirectory(directory);
        var copy = Path.Combine(directory, Path.GetFileName(assembly));
        try
        {
            File.Copy(assembly, copy, overwrite: true);
            if (File.Exists(Path.ChangeExtension(assembly, ".pdb")))
            {
                File.Copy(Path.ChangeExtension(assembly, ".pdb"), Path.ChangeExtension(copy, ".pdb"), overwrite: true);
                PointToOwnPdb(copy);
            }
            return copy;
        }
        catch (IOException)
        {
            return assembly;
        }
    }

    /// <summary>
    /// Edit and continue opens the PDB at the path the assembly records (obj\...\App.pdb) before it looks next to the
    /// assembly, and a build while the app runs overwrites that one. The copy records the copied PDB instead (or, when
    /// that path doesn't fit, a path that doesn't exist, which falls back to it).
    /// </summary>
    internal static void PointToOwnPdb(string assemblyCopy)
    {
        var bytes = File.ReadAllBytes(assemblyCopy);
        using (var reader = new System.Reflection.PortableExecutable.PEReader(new MemoryStream(bytes)))
        {
            foreach (var entry in reader.ReadDebugDirectory().Where(e => e.Type == System.Reflection.PortableExecutable.DebugDirectoryEntryType.CodeView))
            {
                // "RSDS", GUID, age, then the path (UTF-8, NUL-terminated) in the rest of the entry.
                const int header = 4 + 16 + 4;
                var room = entry.DataSize - header - 1;
                var own = Encoding.UTF8.GetBytes(Path.ChangeExtension(assemblyCopy, ".pdb"));
                if (own.Length > room)
                {
                    own = Encoding.UTF8.GetBytes(Path.Combine(Path.GetPathRoot(assemblyCopy)!, "~winapp-moved", Path.GetFileNameWithoutExtension(assemblyCopy) + ".pdb"));
                }
                if (entry.DataPointer <= 0 || own.Length > room)
                {
                    continue;
                }
                Array.Clear(bytes, entry.DataPointer + header, entry.DataSize - header);
                own.CopyTo(bytes, entry.DataPointer + header);
            }
        }
        File.WriteAllBytes(assemblyCopy, bytes);
    }

    private static bool SamePath(string? a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>Reads a file an editor may still hold open.</summary>
    internal static async Task<string> ReadSharedAsync(string path, CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
                return await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (IOException) when (attempt < 10 && File.Exists(path))
            {
                await Task.Delay(30, cancellationToken).ConfigureAwait(false);
            }
        }
    }
}
