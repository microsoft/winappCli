// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Collections.Generic;
using System.Collections.Immutable;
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
using Microsoft.WindowsAppSDK.Analyzers.CodeFixes;
using Microsoft.WindowsAppSDK.Analyzers.Rules;
using Xunit;

namespace Microsoft.WindowsAppSDK.Analyzers.Tests;

public sealed class UwpNamespaceCodeFixProviderTests
{
    [Fact]
    public async Task FixesUsingWindowsUiXamlAndSubnamespaces()
    {
        const string before = """
            using Windows.UI.Xaml;
            using Windows.UI.Xaml.Controls;
            using Windows.UI.Xaml.Media.Animation;

            class C { }
            """;

        const string after = """
            using Microsoft.UI.Xaml;
            using Microsoft.UI.Xaml.Controls;
            using Microsoft.UI.Xaml.Media.Animation;

            class C { }
            """;

        var fixedFiles = await new CodeFixTest<UwpApiAnalyzer, UwpNamespaceCodeFixProvider>()
            .WithProject("App", ("Test0.cs", before))
            .RunFixAllAsync(FixAllScope.Document, "App", "Test0.cs", UwpNamespaceCodeFixProvider.EquivalenceKey);

        Assert.Equal(after, fixedFiles[("App", "Test0.cs")]);
    }

    [Fact]
    public async Task PreservesAliasStaticGlobalAndTrivia()
    {
        const string before = """
            global using Windows.UI.Xaml;
            using static Windows.UI.Xaml.Controls.Canvas;
            using XamlControls = Windows.UI.Xaml.Controls;
            using Windows.UI.Xaml.Media; // keep comment

            class C { }
            """;

        const string after = """
            global using Microsoft.UI.Xaml;
            using static Microsoft.UI.Xaml.Controls.Canvas;
            using XamlControls = Microsoft.UI.Xaml.Controls;
            using Microsoft.UI.Xaml.Media; // keep comment

            class C { }
            """;

        var fixedFiles = await new CodeFixTest<UwpApiAnalyzer, UwpNamespaceCodeFixProvider>()
            .WithProject("App", ("Test0.cs", before))
            .RunFixAllAsync(FixAllScope.Document, "App", "Test0.cs", UwpNamespaceCodeFixProvider.EquivalenceKey);

        Assert.Equal(after, fixedFiles[("App", "Test0.cs")]);
    }

    [Fact]
    public async Task RemovesRedundantUsingWhenMicrosoftNamespaceAlreadyImported()
    {
        const string before = """
            using Windows.UI.Xaml.Controls;
            using Microsoft.UI.Xaml.Controls;

            class C { }
            """;

        const string after = """
            using Microsoft.UI.Xaml.Controls;

            class C { }
            """;

        var result = await new CodeFixTest<UwpApiAnalyzer, UwpNamespaceCodeFixProvider>()
            .WithSource(before, "Test0.cs")
            .RunSingleFixAsync();

        Assert.Single(result.InitialDiagnostics);
        Assert.Single(result.OfferedActions);
        Assert.Equal(after, result.UpdatedSource);
        Assert.Empty(result.RemainingDiagnostics);
    }

    [Fact]
    public async Task FixAllDeduplicatesRedundantAndRepeatedUsings()
    {
        const string before = """
            using Windows.UI.Xaml;
            using Windows.UI.Xaml;
            using Windows.UI.Xaml.Controls;
            using Microsoft.UI.Xaml.Controls;

            class C { }
            """;

        const string after = """
            using Microsoft.UI.Xaml;
            using Microsoft.UI.Xaml.Controls;

            class C { }
            """;

        var fixedFiles = await new CodeFixTest<UwpApiAnalyzer, UwpNamespaceCodeFixProvider>()
            .WithProject("App", ("Test0.cs", before))
            .RunFixAllAsync(FixAllScope.Document, "App", "Test0.cs", UwpNamespaceCodeFixProvider.EquivalenceKey);

        Assert.Equal(after, fixedFiles[("App", "Test0.cs")]);
    }

    [Fact]
    public async Task DoesNotDeduplicateAcrossConditionalDirectives()
    {
        const string before = """
            #if true
            using Windows.UI.Xaml.Controls;
            #endif
            using Microsoft.UI.Xaml.Controls;

            class C { }
            """;

        const string after = """
            #if true
            using Microsoft.UI.Xaml.Controls;
            #endif
            using Microsoft.UI.Xaml.Controls;

            class C { }
            """;

        var result = await new CodeFixTest<UwpApiAnalyzer, UwpNamespaceCodeFixProvider>()
            .WithSource(before, "Test0.cs")
            .RunSingleFixAsync();

        Assert.Single(result.OfferedActions);
        Assert.Equal(after, result.UpdatedSource);
    }

    [Fact]
    public async Task DoesNotFixSimilarlyNamedPrefixWithoutDotBoundary()
    {
        const string before = """
            using Windows.UI.XamlExtensions;

            class C { }
            """;

        var result = await new CodeFixTest<UwpApiAnalyzer, UwpNamespaceCodeFixProvider>()
            .WithSource(before, "Test0.cs")
            .RunSingleFixAsync();

        Assert.Single(result.InitialDiagnostics);
        Assert.Empty(result.OfferedActions);
        Assert.Equal(before, result.UpdatedSource);
    }

    [Fact]
    public async Task FixesWui1001CompositionNamespace()
    {
        const string before = """
            using Windows.UI.Composition;
            using Windows.UI.Xaml;

            class C { }
            """;

        const string after = """
            using Microsoft.UI.Composition;
            using Microsoft.UI.Xaml;

            class C { }
            """;

        var fixedFiles = await new CodeFixTest<ApiMappingAnalyzer, UwpNamespaceCodeFixProvider>()
            .ForceMigration()
            .WithProject("App", ("Test0.cs", before))
            .RunFixAllAsync(FixAllScope.Document, "App", "Test0.cs", UwpNamespaceCodeFixProvider.EquivalenceKey);

        Assert.Equal(after, fixedFiles[("App", "Test0.cs")]);
    }

    [Fact]
    public async Task FixAllWithNullEquivalenceKeyFixesWui1001NamespacesAcrossSolution()
    {
        const string doc1Before = """
            using Windows.UI.Composition;
            class A { }
            """;
        const string doc2Before = """
            using Windows.UI.Xaml;
            class B { }
            """;

        const string doc1After = """
            using Microsoft.UI.Composition;
            class A { }
            """;
        const string doc2After = """
            using Microsoft.UI.Xaml;
            class B { }
            """;

        var fixedFiles = await new CodeFixTest<ApiMappingAnalyzer, UwpNamespaceCodeFixProvider>()
            .ForceMigration()
            .WithProject("AppA", ("A.cs", doc1Before))
            .WithProject("AppB", ("B.cs", doc2Before))
            .RunFixAllAsync(FixAllScope.Solution, "AppA", "A.cs", equivalenceKey: null);

        Assert.Equal(doc1After, fixedFiles[("AppA", "A.cs")]);
        Assert.Equal(doc2After, fixedFiles[("AppB", "B.cs")]);
    }

    [Fact]
    public async Task RegistersSingleCodeActionWhenWui0001AndWui1001OverlapOnSameUsing()
    {
        const string source = """
            using Windows.UI.Xaml;
            class C { }
            """;

        using var workspace = new AdhocWorkspace();
        var projectId = ProjectId.CreateNewId("App");
        var docId = DocumentId.CreateNewId(projectId, "Test0.cs");
        var solution = workspace.CurrentSolution
            .AddProject(ProjectInfo.Create(
                projectId,
                VersionStamp.Create(),
                "App",
                "App",
                LanguageNames.CSharp,
                compilationOptions: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)))
            .AddDocument(DocumentInfo.Create(
                docId,
                "Test0.cs",
                filePath: "App/Test0.cs",
                loader: TextLoader.From(TextAndVersion.Create(SourceText.From(source, Encoding.UTF8), VersionStamp.Create()))));
        Assert.True(workspace.TryApplyChanges(solution));

        var ct = TestContext.Current.CancellationToken;
        var doc = workspace.CurrentSolution.GetDocument(docId)!;
        var compilation = await doc.Project.GetCompilationAsync(ct);
        var analyzers = ImmutableArray.Create<DiagnosticAnalyzer>(new UwpApiAnalyzer(), new ApiMappingAnalyzer());
        var diagnostics = await compilation!.WithAnalyzers(analyzers).GetAnalyzerDiagnosticsAsync(ct);
        var overlapping = diagnostics
            .Where(d => d.Id == DiagnosticIds.UwpXamlNamespace || d.Id == DiagnosticIds.ApiMappingMatch)
            .ToImmutableArray();

        Assert.Equal(2, overlapping.Length);

        var actions = new List<CodeAction>();
        var fixedIds = new List<ImmutableArray<Diagnostic>>();
        var provider = new UwpNamespaceCodeFixProvider();
        var context = new CodeFixContext(
            doc,
            overlapping[0].Location.SourceSpan,
            overlapping,
            (action, fixedDiagnostics) =>
            {
                actions.Add(action);
                fixedIds.Add(fixedDiagnostics);
            },
            ct);

        await provider.RegisterCodeFixesAsync(context);

        Assert.Single(actions);
        Assert.Equal(2, Assert.Single(fixedIds).Length);
    }

    [Fact]
    public async Task FixAllRewritesUsingsInsideBlockAndFileScopedNamespaces()
    {
        const string blockBefore = """
            namespace MyApp
            {
                using Windows.UI.Xaml;
                using Windows.UI.Xaml.Controls;
                using Microsoft.UI.Xaml;

                class A { }
            }
            """;

        const string blockAfter = """
            namespace MyApp
            {
                using Microsoft.UI.Xaml.Controls;
                using Microsoft.UI.Xaml;

                class A { }
            }
            """;

        const string fileScopedBefore = """
            namespace MyApp;

            using Windows.UI.Xaml.Controls;
            using Windows.UI.Xaml.Media;

            class B { }
            """;

        const string fileScopedAfter = """
            namespace MyApp;

            using Microsoft.UI.Xaml.Controls;
            using Microsoft.UI.Xaml.Media;

            class B { }
            """;

        var fixedFiles = await new CodeFixTest<UwpApiAnalyzer, UwpNamespaceCodeFixProvider>()
            .WithProject("App", ("Block.cs", blockBefore), ("FileScoped.cs", fileScopedBefore))
            .RunFixAllAsync(FixAllScope.Project, "App", "Block.cs", UwpNamespaceCodeFixProvider.EquivalenceKey);

        Assert.Equal(blockAfter, fixedFiles[("App", "Block.cs")]);
        Assert.Equal(fileScopedAfter, fixedFiles[("App", "FileScoped.cs")]);
    }

    [Fact]
    public async Task DeduplicatesUsingDirectiveWhenFileStartsWithNullableEnable()
    {
        const string before = """
            #nullable enable
            using Windows.UI.Xaml.Controls;
            using Microsoft.UI.Xaml.Controls;

            class C { }
            """;

        const string after = """
            #nullable enable
            using Microsoft.UI.Xaml.Controls;

            class C { }
            """;

        var result = await new CodeFixTest<UwpApiAnalyzer, UwpNamespaceCodeFixProvider>()
            .WithSource(before)
            .RunSingleFixAsync();

        Assert.Equal(after, result.UpdatedSource);
        Assert.Empty(result.RemainingDiagnostics);
    }

    [Fact]
    public async Task FixAllPreservesLeadingCommentOnLastRemovedDuplicateUsing()
    {
        const string before = """
            using Microsoft.UI.Xaml;
            // important note
            using Windows.UI.Xaml;

            class C { }
            """;

        const string after = """
            using Microsoft.UI.Xaml;
            // important note

            class C { }
            """;

        var fixedFiles = await new CodeFixTest<UwpApiAnalyzer, UwpNamespaceCodeFixProvider>()
            .WithProject("App", ("Test0.cs", before))
            .RunFixAllAsync(FixAllScope.Document, "App", "Test0.cs", UwpNamespaceCodeFixProvider.EquivalenceKey);

        Assert.Equal(after, fixedFiles[("App", "Test0.cs")]);
    }

    [Fact]
    public async Task FixAllPreservesRegionAndNullableWhenRemovingConsecutiveDuplicateUsings()
    {
        const string before = """
            #region Imports
            #nullable enable
            using Windows.UI.Xaml;
            using Windows.UI.Xaml;
            using Microsoft.UI.Xaml;
            #endregion

            class C { }
            """;

        const string after = """
            #region Imports
            #nullable enable
            using Microsoft.UI.Xaml;
            #endregion

            class C { }
            """;

        var fixedFiles = await new CodeFixTest<UwpApiAnalyzer, UwpNamespaceCodeFixProvider>()
            .WithProject("App", ("Test0.cs", before))
            .RunFixAllAsync(FixAllScope.Document, "App", "Test0.cs", UwpNamespaceCodeFixProvider.EquivalenceKey);

        Assert.Equal(after, fixedFiles[("App", "Test0.cs")]);
    }

    [Fact]
    public async Task DoesNotOfferFixForResourcesCoreNamespace()
    {
        const string before = """
            using Windows.ApplicationModel.Resources.Core;

            class C
            {
                string S() => ResourceManager.Current.MainResourceMap.GetValue("Resources/Hi").ValueAsString;
            }
            """;

        var result = await new CodeFixTest<ApiMappingAnalyzer, UwpNamespaceCodeFixProvider>()
            .ForceMigration()
            .WithSource(before)
            .RunSingleFixAsync();

        Assert.Contains(result.InitialDiagnostics, d => d.Id == DiagnosticIds.ApiMappingMatch);
        Assert.Empty(result.OfferedActions);
        Assert.Equal(before, result.UpdatedSource);
    }

    [Fact]
    public async Task DoesNotOfferPrefixOnlyFixForMappedDifferentOrUnsupportedTypeAlias()
    {
        const string before = """
            using Player = Windows.UI.Xaml.Controls.MediaElement;
            using Ink = Windows.UI.Xaml.Controls.InkCanvas;

            class C { }
            """;

        var test = new CodeFixTest<UwpApiAnalyzer, UwpNamespaceCodeFixProvider>()
            .WithSource(before);

        var mediaElementResult = await test.RunSingleFixAsync(diagnosticIndex: 0);
        var inkCanvasResult = await test.RunSingleFixAsync(diagnosticIndex: 1);

        Assert.Equal(2, mediaElementResult.InitialDiagnostics.Length);
        Assert.Empty(mediaElementResult.OfferedActions);
        Assert.Empty(inkCanvasResult.OfferedActions);
    }

    [Fact]
    public async Task FixAllPreservesTrailingCommentsOnRemovedDuplicateUsings()
    {
        const string before = """
            using Microsoft.UI.Xaml;
            using Windows.UI.Xaml; // migration note

            namespace MyApp
            {
                using Windows.UI.Xaml; // first note
                using Windows.UI.Xaml; // second note
                using Microsoft.UI.Xaml;

                class C { }
            }
            """;

        const string after = """
            using Microsoft.UI.Xaml;
            // migration note

            namespace MyApp
            {
                // first note
                // second note
                using Microsoft.UI.Xaml;

                class C { }
            }
            """;

        var fixedFiles = await new CodeFixTest<UwpApiAnalyzer, UwpNamespaceCodeFixProvider>()
            .WithProject("App", ("Test0.cs", before))
            .RunFixAllAsync(FixAllScope.Document, "App", "Test0.cs", UwpNamespaceCodeFixProvider.EquivalenceKey);

        Assert.Equal(after, fixedFiles[("App", "Test0.cs")]);
    }

    [Fact]
    public async Task DoesNotOfferFixForNonExistentTargetNamespaceWhenWinUiIsReferenced()
    {
        const string stubs = """
            namespace Microsoft.UI.Xaml { public class DependencyObject { } }
            namespace Microsoft.UI.Xaml.Controls { public class Button { } }
            """;

        const string before = """
            using Windows.UI.Xaml.Controls;
            using Windows.UI.Xaml.Controls.Maps;

            class C { }
            """;

        const string after = """
            using Microsoft.UI.Xaml.Controls;
            using Windows.UI.Xaml.Controls.Maps;

            class C { }
            """;

        var fixedFiles = await new CodeFixTest<UwpApiAnalyzer, UwpNamespaceCodeFixProvider>()
            .WithProject("App", ("Test0.cs", before), ("Stubs.cs", stubs))
            .RunFixAllAsync(FixAllScope.Document, "App", "Test0.cs", UwpNamespaceCodeFixProvider.EquivalenceKey);

        Assert.Equal(after, fixedFiles[("App", "Test0.cs")]);
    }
}
