// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using Xunit;

namespace Microsoft.WindowsAppSDK.Analyzers.Tests;

/// <summary>
/// Lightweight Roslyn workspace harness for testing <see cref="CodeFixProvider"/> and
/// <see cref="FixAllProvider"/> behavior on top of xUnit v3 without pulling in xUnit v2 packages.
/// </summary>
public sealed class CodeFixTest<TAnalyzer, TCodeFixProvider>
    where TAnalyzer : DiagnosticAnalyzer, new()
    where TCodeFixProvider : CodeFixProvider, new()
{
    private readonly List<TestProjectSpec> _projects = new();
    private bool _forceMigration;

    public CodeFixTest<TAnalyzer, TCodeFixProvider> ForceMigration()
    {
        _forceMigration = true;
        return this;
    }

    public CodeFixTest<TAnalyzer, TCodeFixProvider> WithProject(
        string projectName,
        params (string FileName, string Source)[] documents)
    {
        var spec = new TestProjectSpec(projectName);
        foreach (var (fileName, source) in documents)
        {
            spec.Documents.Add((fileName, source));
        }

        _projects.Add(spec);
        return this;
    }

    public CodeFixTest<TAnalyzer, TCodeFixProvider> WithSource(string source, string fileName = "Test0.cs")
    {
        if (_projects.Count == 0)
        {
            _projects.Add(new TestProjectSpec("TestProject"));
        }

        _projects[0].Documents.Add((fileName, source));
        return this;
    }

    public CodeFixTest<TAnalyzer, TCodeFixProvider> WithAdditionalFile(string fileName, string content)
    {
        if (_projects.Count == 0)
        {
            _projects.Add(new TestProjectSpec("TestProject"));
        }

        _projects[_projects.Count - 1].AdditionalFiles.Add((fileName, content));
        return this;
    }

    public async Task<CodeFixRunResult> RunSingleFixAsync(
        string targetDocumentName = "Test0.cs",
        string? expectedTitle = null,
        int diagnosticIndex = 0)
    {
        using var workspace = CreateWorkspace(out var solution);
        var analyzer = new TAnalyzer();
        var provider = new TCodeFixProvider();

        var targetDoc = FindDocument(solution, targetDocumentName);
        var diagnostics = await GetAnalyzerDiagnosticsAsync(targetDoc.Project, analyzer).ConfigureAwait(false);
        var docDiagnostics = diagnostics
            .Where(d => d.Location.IsInSource
                && string.Equals(d.Location.SourceTree?.FilePath, targetDoc.FilePath, StringComparison.Ordinal)
                && provider.FixableDiagnosticIds.Contains(d.Id))
            .OrderBy(d => d.Location.SourceSpan.Start)
            .ToImmutableArray();

        if (docDiagnostics.Length == 0)
        {
            return new CodeFixRunResult(
                docDiagnostics,
                ImmutableArray<CodeAction>.Empty,
                await ReadDocumentTextAsync(targetDoc).ConfigureAwait(false),
                ImmutableArray<Diagnostic>.Empty);
        }

        var actions = new List<CodeAction>();
        var targetDiagnostic = docDiagnostics[diagnosticIndex];
        var context = new CodeFixContext(
            targetDoc,
            targetDiagnostic,
            (action, _) => actions.Add(action),
            CancellationToken.None);

        await provider.RegisterCodeFixesAsync(context).ConfigureAwait(false);

        if (actions.Count == 0)
        {
            return new CodeFixRunResult(
                docDiagnostics,
                ImmutableArray<CodeAction>.Empty,
                await ReadDocumentTextAsync(targetDoc).ConfigureAwait(false),
                docDiagnostics);
        }

        var chosen = expectedTitle is null
            ? actions[0]
            : Assert.Single(actions, a => string.Equals(a.Title, expectedTitle, StringComparison.Ordinal));

        var updatedSolution = await ApplyCodeActionAsync(workspace, solution, chosen).ConfigureAwait(false);
        var updatedDoc = updatedSolution.GetDocument(targetDoc.Id)!;
        var updatedText = await ReadDocumentTextAsync(updatedDoc).ConfigureAwait(false);

        var remainingDiagnostics = (await GetAnalyzerDiagnosticsAsync(updatedDoc.Project, analyzer).ConfigureAwait(false))
            .Where(d => d.Location.IsInSource
                && string.Equals(d.Location.SourceTree?.FilePath, updatedDoc.FilePath, StringComparison.Ordinal))
            .OrderBy(d => d.Location.SourceSpan.Start)
            .ToImmutableArray();

        return new CodeFixRunResult(
            docDiagnostics,
            actions.ToImmutableArray(),
            updatedText,
            remainingDiagnostics);
    }

    public async Task<ImmutableDictionary<(string ProjectName, string FileName), string>> RunFixAllAsync(
        FixAllScope scope,
        string triggerProjectName,
        string triggerDocumentName,
        string? equivalenceKey)
    {
        using var workspace = CreateWorkspace(out var solution);
        var analyzer = new TAnalyzer();
        var provider = new TCodeFixProvider();
        var fixAllProvider = provider.GetFixAllProvider();
        Assert.NotNull(fixAllProvider);

        var triggerProject = Assert.Single(
            solution.Projects,
            p => string.Equals(p.Name, triggerProjectName, StringComparison.Ordinal));
        var triggerDoc = Assert.Single(
            triggerProject.Documents,
            d => string.Equals(d.Name, triggerDocumentName, StringComparison.Ordinal));

        var diagnosticProvider = new AnalyzerFixAllDiagnosticProvider(
            analyzer,
            provider.FixableDiagnosticIds,
            _forceMigration);
        var fixAllContext = new FixAllContext(
            triggerDoc,
            provider,
            scope,
            equivalenceKey!,
            provider.FixableDiagnosticIds,
            diagnosticProvider,
            CancellationToken.None);

        var fixAllAction = await fixAllProvider!.GetFixAsync(fixAllContext).ConfigureAwait(false);
        var updatedSolution = fixAllAction is null
            ? solution
            : await ApplyCodeActionAsync(workspace, solution, fixAllAction).ConfigureAwait(false);

        var result = ImmutableDictionary.CreateBuilder<(string ProjectName, string FileName), string>();
        foreach (var project in updatedSolution.Projects)
        {
            foreach (var doc in project.Documents)
            {
                result.Add((project.Name, doc.Name), await ReadDocumentTextAsync(doc).ConfigureAwait(false));
            }
        }

        return result.ToImmutable();
    }

    private AdhocWorkspace CreateWorkspace(out Solution solution)
    {
        var workspace = new AdhocWorkspace();
        var currentSolution = workspace.CurrentSolution;

        foreach (var projectSpec in _projects)
        {
            var projectId = ProjectId.CreateNewId(projectSpec.Name);
            var projectInfo = ProjectInfo.Create(
                projectId,
                VersionStamp.Create(),
                projectSpec.Name,
                projectSpec.Name,
                LanguageNames.CSharp,
                compilationOptions: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary),
                parseOptions: CSharpParseOptions.Default,
                metadataReferences: AnalyzerTestSupport.MetadataReferences);

            currentSolution = currentSolution.AddProject(projectInfo);

            foreach (var (fileName, source) in projectSpec.Documents)
            {
                var docId = DocumentId.CreateNewId(projectId, fileName);
                currentSolution = currentSolution.AddDocument(
                    DocumentInfo.Create(
                        docId,
                        fileName,
                        filePath: $"{projectSpec.Name}/{fileName}",
                        loader: TextLoader.From(TextAndVersion.Create(
                            SourceText.From(source, Encoding.UTF8),
                            VersionStamp.Create()))));
            }
            foreach (var (fileName, content) in projectSpec.AdditionalFiles)
            {
                var docId = DocumentId.CreateNewId(projectId, fileName);
                currentSolution = currentSolution.AddAdditionalDocument(
                    DocumentInfo.Create(
                        docId,
                        fileName,
                        filePath: $"{projectSpec.Name}/{fileName}",
                        loader: TextLoader.From(TextAndVersion.Create(
                            SourceText.From(content, Encoding.UTF8),
                            VersionStamp.Create()))));
            }
        }

        Assert.True(workspace.TryApplyChanges(currentSolution));
        solution = workspace.CurrentSolution;
        return workspace;
    }

    private static Document FindDocument(Solution solution, string documentName) =>
        Assert.Single(
            solution.Projects.SelectMany(p => p.Documents),
            d => string.Equals(d.Name, documentName, StringComparison.Ordinal));

    private static async Task<Solution> ApplyCodeActionAsync(
        Workspace workspace,
        Solution originalSolution,
        CodeAction action)
    {
        var operations = await action.GetOperationsAsync(CancellationToken.None).ConfigureAwait(false);
        var applyOp = Assert.Single(operations.OfType<ApplyChangesOperation>());
        return applyOp.ChangedSolution ?? originalSolution;
    }

    private static async Task<string> ReadDocumentTextAsync(Document document)
    {
        var text = await document.GetTextAsync(CancellationToken.None).ConfigureAwait(false);
        return text.ToString();
    }

    private Task<ImmutableArray<Diagnostic>> GetAnalyzerDiagnosticsAsync(
        Project project,
        DiagnosticAnalyzer analyzer) =>
        GetAnalyzerDiagnosticsCoreAsync(project, analyzer, _forceMigration);

    private static async Task<ImmutableArray<Diagnostic>> GetAnalyzerDiagnosticsCoreAsync(
        Project project,
        DiagnosticAnalyzer analyzer,
        bool forceMigration)
    {
        var compilation = await project.GetCompilationAsync(CancellationToken.None).ConfigureAwait(false);
        Assert.NotNull(compilation);

        var additionalTexts = ImmutableArray.CreateBuilder<AdditionalText>();
        foreach (var additionalDoc in project.AdditionalDocuments)
        {
            var text = await additionalDoc.GetTextAsync(CancellationToken.None).ConfigureAwait(false);
            additionalTexts.Add(new AnalyzerTestSupport.InMemoryAdditionalText(additionalDoc.FilePath ?? additionalDoc.Name, text));
        }

        var analyzerOptions = forceMigration
            ? new AnalyzerOptions(additionalTexts.ToImmutable(), new AnalyzerTestSupport.ForceMigrationOptionsProvider())
            : new AnalyzerOptions(additionalTexts.ToImmutable());

        var withAnalyzers = compilation!.WithAnalyzers(
            ImmutableArray.Create(analyzer),
            analyzerOptions);

        var diagnostics = await withAnalyzers.GetAnalyzerDiagnosticsAsync(CancellationToken.None).ConfigureAwait(false);
        return diagnostics
            .Where(d => analyzer.SupportedDiagnostics.Any(s => string.Equals(s.Id, d.Id, StringComparison.Ordinal)))
            .ToImmutableArray();
    }

    private sealed class TestProjectSpec
    {
        public TestProjectSpec(string name) => Name = name;
        public string Name { get; }
        public List<(string FileName, string Source)> Documents { get; } = new();
        public List<(string FileName, string Content)> AdditionalFiles { get; } = new();
    }

    private sealed class AnalyzerFixAllDiagnosticProvider : FixAllContext.DiagnosticProvider
    {
        private readonly DiagnosticAnalyzer _analyzer;
        private readonly ImmutableHashSet<string> _fixableIds;
        private readonly bool _forceMigration;

        public AnalyzerFixAllDiagnosticProvider(
            DiagnosticAnalyzer analyzer,
            ImmutableArray<string> fixableIds,
            bool forceMigration)
        {
            _analyzer = analyzer;
            _fixableIds = fixableIds.ToImmutableHashSet(StringComparer.Ordinal);
            _forceMigration = forceMigration;
        }

        public override async Task<IEnumerable<Diagnostic>> GetDocumentDiagnosticsAsync(
            Document document,
            CancellationToken cancellationToken)
        {
            var diagnostics = await GetAnalyzerDiagnosticsCoreAsync(document.Project, _analyzer, _forceMigration)
                .ConfigureAwait(false);
            return diagnostics.Where(d =>
                _fixableIds.Contains(d.Id)
                && d.Location.IsInSource
                && string.Equals(d.Location.SourceTree?.FilePath, document.FilePath, StringComparison.Ordinal));
        }

        public override async Task<IEnumerable<Diagnostic>> GetAllDiagnosticsAsync(
            Project project,
            CancellationToken cancellationToken)
        {
            var diagnostics = await GetAnalyzerDiagnosticsCoreAsync(project, _analyzer, _forceMigration)
                .ConfigureAwait(false);
            return diagnostics.Where(d => _fixableIds.Contains(d.Id));
        }

        public override Task<IEnumerable<Diagnostic>> GetProjectDiagnosticsAsync(
            Project project,
            CancellationToken cancellationToken) =>
            Task.FromResult<IEnumerable<Diagnostic>>(Array.Empty<Diagnostic>());
    }
}

public sealed record CodeFixRunResult(
    ImmutableArray<Diagnostic> InitialDiagnostics,
    ImmutableArray<CodeAction> OfferedActions,
    string UpdatedSource,
    ImmutableArray<Diagnostic> RemainingDiagnostics);
