// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Threading.Tasks;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.WindowsAppSDK.Analyzers.CodeFixes;
using Microsoft.WindowsAppSDK.Analyzers.Rules;
using Xunit;

namespace Microsoft.WindowsAppSDK.Analyzers.Tests;

public sealed class DispatcherCodeFixProviderTests
{
    private const string WinUiStubs = """
        namespace Windows.Foundation
        {
            public interface IAsyncAction
            {
                System.Runtime.CompilerServices.TaskAwaiter GetAwaiter();
            }
        }

        namespace Windows.UI.Core
        {
            public enum CoreDispatcherPriority
            {
                Idle = -2,
                Low = -1,
                Normal = 0,
                High = 1,
            }

            public delegate void DispatchedHandler();

            public sealed class CoreDispatcher
            {
                public bool HasThreadAccess => true;
                public void RunAsync(int priority, System.Action callback) { }
                public Windows.Foundation.IAsyncAction RunAsync(CoreDispatcherPriority priority, DispatchedHandler agileCallback) => null!;
            }

            public sealed class CoreWindow
            {
                public CoreDispatcher Dispatcher => new CoreDispatcher();
            }
        }

        namespace Microsoft.UI.Dispatching
        {
            public enum DispatcherQueuePriority
            {
                Low = -10,
                Normal = 0,
                High = 10,
            }

            public delegate void DispatcherQueueHandler();

            public sealed class DispatcherQueue
            {
                public bool HasThreadAccess => true;
                public bool TryEnqueue(DispatcherQueueHandler callback) => true;
                public bool TryEnqueue(DispatcherQueuePriority priority, DispatcherQueueHandler callback) => true;
            }
        }

        namespace Microsoft.UI.Xaml
        {
            public class DependencyObject
            {
                public Windows.UI.Core.CoreDispatcher Dispatcher => new Windows.UI.Core.CoreDispatcher();
                public Microsoft.UI.Dispatching.DispatcherQueue DispatcherQueue => new Microsoft.UI.Dispatching.DispatcherQueue();
            }

            public class Window
            {
                public Windows.UI.Core.CoreDispatcher Dispatcher => new Windows.UI.Core.CoreDispatcher();
                public Microsoft.UI.Dispatching.DispatcherQueue DispatcherQueue => new Microsoft.UI.Dispatching.DispatcherQueue();
            }
        }

        namespace Microsoft.UI.Xaml.Controls
        {
            public class Page : Microsoft.UI.Xaml.DependencyObject { }
            public class Border : Microsoft.UI.Xaml.DependencyObject { }
        }
        """;

    [Fact]
    public async Task FixesUnqualifiedDispatcherHasThreadAccess()
    {
        const string before = """
            using Microsoft.UI.Xaml.Controls;

            class MyPage : Page
            {
                bool Check() => Dispatcher.HasThreadAccess;
            }
            """;

        const string after = """
            using Microsoft.UI.Xaml.Controls;

            class MyPage : Page
            {
                bool Check() => DispatcherQueue.HasThreadAccess;
            }
            """;

        var result = await new CodeFixTest<UwpApiAnalyzer, DispatcherCodeFixProvider>()
            .WithSource(before, "Test0.cs")
            .WithSource(WinUiStubs, "Stubs.cs")
            .RunSingleFixAsync(expectedTitle: DispatcherCodeFixProvider.CodeFixTitle);

        Assert.Single(result.InitialDiagnostics);
        Assert.Single(result.OfferedActions);
        Assert.Equal(DispatcherCodeFixProvider.EquivalenceKey, result.OfferedActions[0].EquivalenceKey);
        Assert.Equal(after, result.UpdatedSource);
        Assert.Empty(result.RemainingDiagnostics);
    }

    [Fact]
    public async Task FixesThisAndBaseQualifiedDispatcherHasThreadAccess()
    {
        const string before = """
            using Microsoft.UI.Xaml.Controls;

            class MyPage : Page
            {
                bool CheckThis() => this.Dispatcher.HasThreadAccess;
                bool CheckBase() => base.Dispatcher.HasThreadAccess;
            }
            """;

        const string after = """
            using Microsoft.UI.Xaml.Controls;

            class MyPage : Page
            {
                bool CheckThis() => this.DispatcherQueue.HasThreadAccess;
                bool CheckBase() => base.DispatcherQueue.HasThreadAccess;
            }
            """;

        var fixedFiles = await new CodeFixTest<UwpApiAnalyzer, DispatcherCodeFixProvider>()
            .WithProject("App", ("Test0.cs", before), ("Stubs.cs", WinUiStubs))
            .RunFixAllAsync(FixAllScope.Document, "App", "Test0.cs", DispatcherCodeFixProvider.EquivalenceKey);

        Assert.Equal(after, fixedFiles[("App", "Test0.cs")]);
    }

    [Fact]
    public async Task FixesDependencyObjectWindowAndConditionalAccess()
    {
        const string before = """
            using Microsoft.UI.Xaml;
            using Microsoft.UI.Xaml.Controls;

            class Helper
            {
                bool Check(Border border, Window window, Border? maybeBorder)
                {
                    var a = border.Dispatcher.HasThreadAccess;
                    var b = window.Dispatcher.HasThreadAccess;
                    var c = maybeBorder?.Dispatcher.HasThreadAccess ?? false;
                    return a && b && c;
                }
            }
            """;

        const string after = """
            using Microsoft.UI.Xaml;
            using Microsoft.UI.Xaml.Controls;

            class Helper
            {
                bool Check(Border border, Window window, Border? maybeBorder)
                {
                    var a = border.DispatcherQueue.HasThreadAccess;
                    var b = window.DispatcherQueue.HasThreadAccess;
                    var c = maybeBorder?.DispatcherQueue.HasThreadAccess ?? false;
                    return a && b && c;
                }
            }
            """;

        var fixedFiles = await new CodeFixTest<UwpApiAnalyzer, DispatcherCodeFixProvider>()
            .WithProject("App", ("Test0.cs", before), ("Stubs.cs", WinUiStubs))
            .RunFixAllAsync(FixAllScope.Document, "App", "Test0.cs", DispatcherCodeFixProvider.EquivalenceKey);

        Assert.Equal(after, fixedFiles[("App", "Test0.cs")]);
    }

    [Fact]
    public async Task PreservesTriviaAndHandlesMultipleOccurrencesOnOneLine()
    {
        const string before = """
            using Microsoft.UI.Xaml.Controls;

            class MyPage : Page
            {
                bool Check() => /*a*/ Dispatcher /*b*/.HasThreadAccess && this./*c*/Dispatcher.HasThreadAccess;
            }
            """;

        const string after = """
            using Microsoft.UI.Xaml.Controls;

            class MyPage : Page
            {
                bool Check() => /*a*/ DispatcherQueue /*b*/.HasThreadAccess && this./*c*/DispatcherQueue.HasThreadAccess;
            }
            """;

        var fixedFiles = await new CodeFixTest<UwpApiAnalyzer, DispatcherCodeFixProvider>()
            .WithProject("App", ("Test0.cs", before), ("Stubs.cs", WinUiStubs))
            .RunFixAllAsync(FixAllScope.Document, "App", "Test0.cs", DispatcherCodeFixProvider.EquivalenceKey);

        Assert.Equal(after, fixedFiles[("App", "Test0.cs")]);
    }

    [Fact]
    public async Task DoesNotOfferFixForDispatcherRunAsync()
    {
        const string before = """
            using Microsoft.UI.Xaml.Controls;

            class MyPage : Page
            {
                void Update() => Dispatcher.RunAsync(0, () => { });
            }
            """;

        var result = await new CodeFixTest<UwpApiAnalyzer, DispatcherCodeFixProvider>()
            .WithSource(before, "Test0.cs")
            .WithSource(WinUiStubs, "Stubs.cs")
            .RunSingleFixAsync();

        Assert.Single(result.InitialDiagnostics);
        Assert.Empty(result.OfferedActions);
        Assert.Equal(before, result.UpdatedSource);
    }

    [Fact]
    public async Task DoesNotOfferFixForCoreDispatcherTypeReference()
    {
        const string before = """
            using Windows.UI.Core;
            using Microsoft.UI.Xaml.Controls;

            class MyPage : Page
            {
                CoreDispatcher? _d;
            }
            """;

        var result = await new CodeFixTest<UwpApiAnalyzer, DispatcherCodeFixProvider>()
            .WithSource(before, "Test0.cs")
            .WithSource(WinUiStubs, "Stubs.cs")
            .RunSingleFixAsync();

        Assert.Single(result.InitialDiagnostics);
        Assert.Empty(result.OfferedActions);
    }

    [Fact]
    public async Task DoesNotOfferFixWhenDispatcherQueueIsShadowedByLocalVariable()
    {
        const string before = """
            using Microsoft.UI.Xaml.Controls;

            class MyPage : Page
            {
                bool Check()
                {
                    var DispatcherQueue = new object();
                    _ = DispatcherQueue;
                    return Dispatcher.HasThreadAccess;
                }
            }
            """;

        var result = await new CodeFixTest<UwpApiAnalyzer, DispatcherCodeFixProvider>()
            .WithSource(before, "Test0.cs")
            .WithSource(WinUiStubs, "Stubs.cs")
            .RunSingleFixAsync();

        Assert.Single(result.InitialDiagnostics);
        Assert.Empty(result.OfferedActions);
    }

    [Fact]
    public async Task DoesNotOfferFixWhenDispatcherQueueIsShadowedByMember()
    {
        const string before = """
            using Microsoft.UI.Xaml.Controls;

            class MyPage : Page
            {
                public new string DispatcherQueue => "";
                bool Check() => this.Dispatcher.HasThreadAccess;
            }
            """;

        var result = await new CodeFixTest<UwpApiAnalyzer, DispatcherCodeFixProvider>()
            .WithSource(before, "Test0.cs")
            .WithSource(WinUiStubs, "Stubs.cs")
            .RunSingleFixAsync();

        Assert.Single(result.InitialDiagnostics);
        Assert.Empty(result.OfferedActions);
    }

    [Fact]
    public async Task DoesNotOfferFixForCoreWindowDispatcher()
    {
        const string before = """
            using Windows.UI.Core;
            using Microsoft.UI.Xaml.Controls;

            class MyPage : Page
            {
                bool Check(CoreWindow cw) => cw.Dispatcher.HasThreadAccess;
            }
            """;

        var result = await new CodeFixTest<UwpApiAnalyzer, DispatcherCodeFixProvider>()
            .WithSource(before, "Test0.cs")
            .WithSource(WinUiStubs, "Stubs.cs")
            .RunSingleFixAsync();

        Assert.Single(result.InitialDiagnostics);
        Assert.Empty(result.OfferedActions);
    }

    [Fact]
    public async Task DoesNotOfferFixWhenSymbolsAreUnresolved()
    {
        const string before = """
            using Microsoft.UI.Xaml.Controls;

            class MyPage : Page
            {
                bool Check() => Dispatcher.HasThreadAccess;
            }
            """;

        var result = await new CodeFixTest<UwpApiAnalyzer, DispatcherCodeFixProvider>()
            .WithSource(before, "Test0.cs")
            .RunSingleFixAsync();

        Assert.Single(result.InitialDiagnostics);
        Assert.Empty(result.OfferedActions);
    }

    [Fact]
    public async Task DoesNotOfferFixWhenTargetTypeHasNoDispatcherQueueProperty()
    {
        const string stubsWithoutQueue = """
            namespace Windows.UI.Core
            {
                public sealed class CoreDispatcher
                {
                    public bool HasThreadAccess => true;
                }
            }

            namespace Microsoft.UI.Xaml
            {
                public class DependencyObject
                {
                    public Windows.UI.Core.CoreDispatcher Dispatcher => new Windows.UI.Core.CoreDispatcher();
                }
            }

            namespace Microsoft.UI.Xaml.Controls
            {
                public class Page : Microsoft.UI.Xaml.DependencyObject { }
            }
            """;

        const string before = """
            using Microsoft.UI.Xaml.Controls;

            class MyPage : Page
            {
                bool Check() => Dispatcher.HasThreadAccess;
            }
            """;

        var result = await new CodeFixTest<UwpApiAnalyzer, DispatcherCodeFixProvider>()
            .WithSource(before, "Test0.cs")
            .WithSource(stubsWithoutQueue, "Stubs.cs")
            .RunSingleFixAsync();

        Assert.Single(result.InitialDiagnostics);
        Assert.Empty(result.OfferedActions);
    }

    [Fact]
    public async Task DoesNotOfferFixInsideNameof()
    {
        const string before = """
            using Microsoft.UI.Xaml.Controls;

            class MyPage : Page
            {
                string Name() => nameof(Dispatcher.HasThreadAccess);
            }
            """;

        var result = await new CodeFixTest<UwpApiAnalyzer, DispatcherCodeFixProvider>()
            .WithSource(before, "Test0.cs")
            .WithSource(WinUiStubs, "Stubs.cs")
            .RunSingleFixAsync();

        Assert.Empty(result.OfferedActions);
    }

    [Fact]
    public async Task FixAllDocumentFixesOnlySafeOccurrencesAndLeavesRunAsyncUntouched()
    {
        const string before = """
            using Microsoft.UI.Xaml.Controls;

            class MyPage : Page
            {
                void Work()
                {
                    if (!Dispatcher.HasThreadAccess)
                    {
                        Dispatcher.RunAsync(0, () => { });
                    }
                    var ok = this.Dispatcher.HasThreadAccess;
                }
            }
            """;

        const string after = """
            using Microsoft.UI.Xaml.Controls;

            class MyPage : Page
            {
                void Work()
                {
                    if (!DispatcherQueue.HasThreadAccess)
                    {
                        Dispatcher.RunAsync(0, () => { });
                    }
                    var ok = this.DispatcherQueue.HasThreadAccess;
                }
            }
            """;

        var fixedFiles = await new CodeFixTest<UwpApiAnalyzer, DispatcherCodeFixProvider>()
            .WithProject("App", ("Test0.cs", before), ("Stubs.cs", WinUiStubs))
            .RunFixAllAsync(FixAllScope.Document, "App", "Test0.cs", DispatcherCodeFixProvider.EquivalenceKey);

        Assert.Equal(after, fixedFiles[("App", "Test0.cs")]);
    }

    [Fact]
    public async Task FixAllProjectFixesAcrossMultipleDocumentsInSameProjectOnly()
    {
        const string doc1Before = """
            using Microsoft.UI.Xaml.Controls;
            class PageA : Page { bool A() => Dispatcher.HasThreadAccess; }
            """;
        const string doc2Before = """
            using Microsoft.UI.Xaml.Controls;
            class PageB : Page { bool B() => this.Dispatcher.HasThreadAccess; }
            """;
        const string otherProjectBefore = """
            using Microsoft.UI.Xaml.Controls;
            class PageC : Page { bool C() => Dispatcher.HasThreadAccess; }
            """;

        const string doc1After = """
            using Microsoft.UI.Xaml.Controls;
            class PageA : Page { bool A() => DispatcherQueue.HasThreadAccess; }
            """;
        const string doc2After = """
            using Microsoft.UI.Xaml.Controls;
            class PageB : Page { bool B() => this.DispatcherQueue.HasThreadAccess; }
            """;

        var fixedFiles = await new CodeFixTest<UwpApiAnalyzer, DispatcherCodeFixProvider>()
            .WithProject("AppA", ("PageA.cs", doc1Before), ("PageB.cs", doc2Before), ("Stubs.cs", WinUiStubs))
            .WithProject("AppB", ("PageC.cs", otherProjectBefore), ("Stubs.cs", WinUiStubs))
            .RunFixAllAsync(FixAllScope.Project, "AppA", "PageA.cs", DispatcherCodeFixProvider.EquivalenceKey);

        Assert.Equal(doc1After, fixedFiles[("AppA", "PageA.cs")]);
        Assert.Equal(doc2After, fixedFiles[("AppA", "PageB.cs")]);
        Assert.Equal(otherProjectBefore, fixedFiles[("AppB", "PageC.cs")]);
    }

    [Fact]
    public async Task FixAllSolutionFixesAcrossAllProjects()
    {
        const string doc1Before = """
            using Microsoft.UI.Xaml.Controls;
            class PageA : Page { bool A() => Dispatcher.HasThreadAccess; }
            """;
        const string doc2Before = """
            using Microsoft.UI.Xaml.Controls;
            class PageB : Page { bool B() => this.Dispatcher.HasThreadAccess; }
            """;

        const string doc1After = """
            using Microsoft.UI.Xaml.Controls;
            class PageA : Page { bool A() => DispatcherQueue.HasThreadAccess; }
            """;
        const string doc2After = """
            using Microsoft.UI.Xaml.Controls;
            class PageB : Page { bool B() => this.DispatcherQueue.HasThreadAccess; }
            """;

        var fixedFiles = await new CodeFixTest<UwpApiAnalyzer, DispatcherCodeFixProvider>()
            .WithProject("AppA", ("PageA.cs", doc1Before), ("Stubs.cs", WinUiStubs))
            .WithProject("AppB", ("PageB.cs", doc2Before), ("Stubs.cs", WinUiStubs))
            .RunFixAllAsync(FixAllScope.Solution, "AppA", "PageA.cs", DispatcherCodeFixProvider.EquivalenceKey);

        Assert.Equal(doc1After, fixedFiles[("AppA", "PageA.cs")]);
        Assert.Equal(doc2After, fixedFiles[("AppB", "PageB.cs")]);
    }

    [Fact]
    public async Task FixAllWithNullEquivalenceKeyFixesSafeOccurrences()
    {
        const string before = """
            using Microsoft.UI.Xaml.Controls;

            class MyPage : Page
            {
                void Update() => Dispatcher.RunAsync(0, () => { });
                bool Check() => Dispatcher.HasThreadAccess;
            }
            """;

        const string after = """
            using Microsoft.UI.Xaml.Controls;

            class MyPage : Page
            {
                void Update() => Dispatcher.RunAsync(0, () => { });
                bool Check() => DispatcherQueue.HasThreadAccess;
            }
            """;

        var fixedFiles = await new CodeFixTest<UwpApiAnalyzer, DispatcherCodeFixProvider>()
            .WithProject("App", ("Test0.cs", before), ("Stubs.cs", WinUiStubs))
            .RunFixAllAsync(FixAllScope.Solution, "App", "Test0.cs", equivalenceKey: null);

        Assert.Equal(after, fixedFiles[("App", "Test0.cs")]);
    }

    [Fact]
    public async Task FixesUnawaitedRunAsyncNormalWithOneArgTryEnqueue()
    {
        const string before = """
            using Microsoft.UI.Xaml.Controls;
            using Windows.UI.Core;

            class MyPage : Page
            {
                void Update()
                {
                    Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () => DoWork());
                    _ = this.Dispatcher.RunAsync(CoreDispatcherPriority.Normal, new DispatchedHandler(DoWork));
                }

                void DoWork() { }
            }
            """;

        const string after = """
            using Microsoft.UI.Xaml.Controls;
            using Windows.UI.Core;

            class MyPage : Page
            {
                void Update()
                {
                    DispatcherQueue.TryEnqueue(() => DoWork());
                    this.DispatcherQueue.TryEnqueue(DoWork);
                }

                void DoWork() { }
            }
            """;

        var fixedFiles = await new CodeFixTest<UwpApiAnalyzer, DispatcherCodeFixProvider>()
            .WithProject("App", ("Test0.cs", before), ("Stubs.cs", WinUiStubs))
            .RunFixAllAsync(FixAllScope.Document, "App", "Test0.cs", DispatcherCodeFixProvider.EquivalenceKey);

        Assert.Equal(after, fixedFiles[("App", "Test0.cs")]);
    }

    [Fact]
    public async Task FixesUnawaitedRunAsyncHighAndLowAndAddsUsingOnce()
    {
        const string before = """
            using Microsoft.UI.Xaml;
            using Microsoft.UI.Xaml.Controls;
            using Windows.UI.Core;

            class MyPage : Page
            {
                void Update(Border? maybeBorder, Window window)
                {
                    Dispatcher.RunAsync(CoreDispatcherPriority.High, () => DoWork());
                    _ = maybeBorder?.Dispatcher.RunAsync(CoreDispatcherPriority.Low, DoWork);
                    window.Dispatcher.RunAsync(agileCallback: () => DoWork(), priority: CoreDispatcherPriority.High);
                }

                void DoWork() { }
            }
            """;

        const string after = """
            using Microsoft.UI.Dispatching;
            using Microsoft.UI.Xaml;
            using Microsoft.UI.Xaml.Controls;
            using Windows.UI.Core;

            class MyPage : Page
            {
                void Update(Border? maybeBorder, Window window)
                {
                    DispatcherQueue.TryEnqueue(DispatcherQueuePriority.High, () => DoWork());
                    maybeBorder?.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, DoWork);
                    window.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.High, () => DoWork());
                }

                void DoWork() { }
            }
            """;

        var fixedFiles = await new CodeFixTest<UwpApiAnalyzer, DispatcherCodeFixProvider>()
            .WithProject("App", ("Test0.cs", before), ("Stubs.cs", WinUiStubs))
            .RunFixAllAsync(FixAllScope.Document, "App", "Test0.cs", DispatcherCodeFixProvider.EquivalenceKey);

        Assert.Equal(after, fixedFiles[("App", "Test0.cs")]);
    }

    [Fact]
    public async Task FixesVoidExpressionBodiedMethodAndNestedHasThreadAccess()
    {
        const string before = """
            using Microsoft.UI.Xaml.Controls;
            using Windows.UI.Core;

            class MyPage : Page
            {
                void Update() => Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
                {
                    var ok = Dispatcher.HasThreadAccess;
                    _ = ok;
                });
            }
            """;

        const string after = """
            using Microsoft.UI.Xaml.Controls;
            using Windows.UI.Core;

            class MyPage : Page
            {
                void Update() => DispatcherQueue.TryEnqueue(() =>
                {
                    var ok = DispatcherQueue.HasThreadAccess;
                    _ = ok;
                });
            }
            """;

        var fixedFiles = await new CodeFixTest<UwpApiAnalyzer, DispatcherCodeFixProvider>()
            .WithProject("App", ("Test0.cs", before), ("Stubs.cs", WinUiStubs))
            .RunFixAllAsync(FixAllScope.Document, "App", "Test0.cs", DispatcherCodeFixProvider.EquivalenceKey);

        Assert.Equal(after, fixedFiles[("App", "Test0.cs")]);
    }

    [Fact]
    public async Task QualifiesDispatcherQueuePriorityWhenShadowedInRunAsyncFix()
    {
        const string before = """
            using Microsoft.UI.Xaml.Controls;
            using Windows.UI.Core;

            class MyPage : Page
            {
                void Update()
                {
                    var DispatcherQueuePriority = 0;
                    _ = DispatcherQueuePriority;
                    Dispatcher.RunAsync(CoreDispatcherPriority.High, () => { });
                }
            }
            """;

        const string after = """
            using Microsoft.UI.Xaml.Controls;
            using Windows.UI.Core;

            class MyPage : Page
            {
                void Update()
                {
                    var DispatcherQueuePriority = 0;
                    _ = DispatcherQueuePriority;
                    DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.High, () => { });
                }
            }
            """;

        var result = await new CodeFixTest<UwpApiAnalyzer, DispatcherCodeFixProvider>()
            .WithSource(before, "Test0.cs")
            .WithSource(WinUiStubs, "Stubs.cs")
            .RunSingleFixAsync(expectedTitle: DispatcherCodeFixProvider.RunAsyncCodeFixTitle);

        Assert.Equal(after, result.UpdatedSource);
        Assert.Empty(result.RemainingDiagnostics);
    }

    [Fact]
    public async Task DoesNotOfferFixForAwaitedCapturedIdleOrDelegateVariableRunAsync()
    {
        const string before = """
            using System.Threading.Tasks;
            using Microsoft.UI.Xaml.Controls;
            using Windows.Foundation;
            using Windows.UI.Core;

            class MyPage : Page
            {
                async Task UpdateAsync(CoreDispatcherPriority priority, DispatchedHandler handler)
                {
                    await Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () => { });
                    var action = Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () => { });
                    _ = action;
                    Dispatcher.RunAsync(CoreDispatcherPriority.Idle, () => { });
                    Dispatcher.RunAsync(priority, () => { });
                    Dispatcher.RunAsync(CoreDispatcherPriority.Normal, handler);
                }

                IAsyncAction ReturnAsync() => Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () => { });
            }
            """;

        var fixedFiles = await new CodeFixTest<UwpApiAnalyzer, DispatcherCodeFixProvider>()
            .WithProject("App", ("Test0.cs", before), ("Stubs.cs", WinUiStubs))
            .RunFixAllAsync(FixAllScope.Document, "App", "Test0.cs", equivalenceKey: null);

        Assert.Equal(before, fixedFiles[("App", "Test0.cs")]);
    }

    [Fact]
    public async Task RunAsyncFixInsertsDispatchingUsingAfterGlobalUsingAndOutsideConditionalDirective()
    {
        const string globalUsingBefore = """
            global using System;
            using Microsoft.UI.Xaml.Controls;
            using Windows.UI.Core;

            class MyPage : Page
            {
                void Update()
                {
                    Dispatcher.RunAsync(CoreDispatcherPriority.High, () => { });
                }
            }
            """;

        const string globalUsingAfter = """
            global using System;
            using Microsoft.UI.Dispatching;
            using Microsoft.UI.Xaml.Controls;
            using Windows.UI.Core;

            class MyPage : Page
            {
                void Update()
                {
                    DispatcherQueue.TryEnqueue(DispatcherQueuePriority.High, () => { });
                }
            }
            """;

        const string conditionalBefore = """
            #if DEBUG
            using System;
            #endif
            using Microsoft.UI.Xaml.Controls;
            using Windows.UI.Core;

            class MyPage2 : Page
            {
                void Update()
                {
                    Dispatcher.RunAsync(CoreDispatcherPriority.High, () => { });
                }
            }
            """;

        const string conditionalAfter = """
            #if DEBUG
            using System;
            #endif
            using Microsoft.UI.Xaml.Controls;
            using Windows.UI.Core;

            class MyPage2 : Page
            {
                void Update()
                {
                    DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.High, () => { });
                }
            }
            """;

        const string noUsingsDocCommentBefore = """
            /// <summary>Page summary.</summary>
            class MyPage3 { }
            """;

        const string noUsingsDocCommentAfter = """
            using Microsoft.UI.Dispatching;

            /// <summary>Page summary.</summary>
            class MyPage3 { }
            """;

        var fixedGlobal = await new CodeFixTest<UwpApiAnalyzer, DispatcherCodeFixProvider>()
            .WithSource(globalUsingBefore, "Test0.cs")
            .WithSource(WinUiStubs, "Stubs.cs")
            .RunSingleFixAsync(expectedTitle: DispatcherCodeFixProvider.RunAsyncCodeFixTitle);
        Assert.Equal(globalUsingAfter, fixedGlobal.UpdatedSource);

        var fixedConditional = await new CodeFixTest<UwpApiAnalyzer, DispatcherCodeFixProvider>()
            .WithSource(conditionalBefore, "Test0.cs")
            .WithSource(WinUiStubs, "Stubs.cs")
            .RunSingleFixAsync(expectedTitle: DispatcherCodeFixProvider.RunAsyncCodeFixTitle);
        Assert.Equal(conditionalAfter, fixedConditional.UpdatedSource);

        var root = Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree
            .ParseText(noUsingsDocCommentBefore, cancellationToken: TestContext.Current.CancellationToken)
            .GetRoot(TestContext.Current.CancellationToken);
        var updatedRoot = CodeFixHelpers.EnsureUsingDirective(root, CodeFixHelpers.DispatchingNamespace);
        Assert.Equal(noUsingsDocCommentAfter, updatedRoot.ToFullString());
    }

    [Fact]
    public async Task DoesNotOfferRunAsyncFixForDelegateWrappedActionVariable()
    {
        const string before = """
            using System;
            using Microsoft.UI.Xaml.Controls;
            using Windows.UI.Core;

            class MyPage : Page
            {
                void Update(Action action)
                {
                    Dispatcher.RunAsync(CoreDispatcherPriority.Normal, new DispatchedHandler(action));
                }
            }
            """;

        var result = await new CodeFixTest<UwpApiAnalyzer, DispatcherCodeFixProvider>()
            .WithSource(before, "Test0.cs")
            .WithSource(WinUiStubs, "Stubs.cs")
            .RunSingleFixAsync();

        Assert.DoesNotContain(result.OfferedActions, a => a.Title == DispatcherCodeFixProvider.RunAsyncCodeFixTitle);
    }

    [Fact]
    public async Task UnwrapsExplicitDispatchedHandlerCastAndTargetTypedNew()
    {
        const string before = """
            using Microsoft.UI.Xaml.Controls;
            using Windows.UI.Core;

            class MyPage : Page
            {
                void DoWork() { }

                void Update()
                {
                    Dispatcher.RunAsync(CoreDispatcherPriority.Normal, (DispatchedHandler)DoWork);
                    Dispatcher.RunAsync(CoreDispatcherPriority.Normal, (DispatchedHandler)(() => DoWork()));
                    Dispatcher.RunAsync(CoreDispatcherPriority.Normal, new(DoWork));
                }
            }
            """;

        const string after = """
            using Microsoft.UI.Xaml.Controls;
            using Windows.UI.Core;

            class MyPage : Page
            {
                void DoWork() { }

                void Update()
                {
                    DispatcherQueue.TryEnqueue(DoWork);
                    DispatcherQueue.TryEnqueue(() => DoWork());
                    DispatcherQueue.TryEnqueue(DoWork);
                }
            }
            """;

        var fixedFiles = await new CodeFixTest<UwpApiAnalyzer, DispatcherCodeFixProvider>()
            .WithProject("App", ("Test0.cs", before), ("Stubs.cs", WinUiStubs))
            .RunFixAllAsync(FixAllScope.Document, "App", "Test0.cs", DispatcherCodeFixProvider.EquivalenceKey);

        Assert.Equal(after, fixedFiles[("App", "Test0.cs")]);
    }

    [Fact]
    public async Task DoesNotOfferRunAsyncFixWhenArgumentsContainPreprocessorDirectives()
    {
        const string before = """
            using Microsoft.UI.Xaml.Controls;
            using Windows.UI.Core;

            class MyPage : Page
            {
                void Update()
                {
                    Dispatcher.RunAsync(
            #if DEBUG
                        CoreDispatcherPriority.Normal,
            #else
                        CoreDispatcherPriority.High,
            #endif
                        () => { });
                }
            }
            """;

        var result = await new CodeFixTest<UwpApiAnalyzer, DispatcherCodeFixProvider>()
            .WithSource(before, "Test0.cs")
            .WithSource(WinUiStubs, "Stubs.cs")
            .RunSingleFixAsync();

        Assert.DoesNotContain(result.OfferedActions, a => a.Title == DispatcherCodeFixProvider.RunAsyncCodeFixTitle);
    }

    [Fact]
    public async Task WrapsExpressionBodiedLambdaInBlockToPreserveActionOverloadResolution()
    {
        const string before = """
            using System;
            using Microsoft.UI.Xaml.Controls;
            using Windows.UI.Core;

            class MyPage : Page
            {
                static void Schedule(Action action) => action();
                static void Schedule(Func<bool> func) => func();

                void DoWork() { }

                void Update()
                {
                    Schedule(() => Dispatcher.RunAsync(CoreDispatcherPriority.Normal, DoWork));
                }
            }
            """;

        const string after = """
            using System;
            using Microsoft.UI.Xaml.Controls;
            using Windows.UI.Core;

            class MyPage : Page
            {
                static void Schedule(Action action) => action();
                static void Schedule(Func<bool> func) => func();

                void DoWork() { }

                void Update()
                {
                    Schedule(() => { DispatcherQueue.TryEnqueue(DoWork); });
                }
            }
            """;

        var result = await new CodeFixTest<UwpApiAnalyzer, DispatcherCodeFixProvider>()
            .WithSource(before, "Test0.cs")
            .WithSource(WinUiStubs, "Stubs.cs")
            .RunSingleFixAsync(expectedTitle: DispatcherCodeFixProvider.RunAsyncCodeFixTitle);

        Assert.Equal(after, result.UpdatedSource);
    }

    [Fact]
    public async Task PreservesMultilineFormattingAndCommaCommentsInRunAsync()
    {
        const string before = """
            using Microsoft.UI.Dispatching;
            using Microsoft.UI.Xaml.Controls;
            using Windows.UI.Core;

            class MyPage : Page
            {
                void DoWork() { }

                void Update()
                {
                    Dispatcher.RunAsync(
                        CoreDispatcherPriority.Normal,
                        () =>
                        {
                            DoWork();
                        });

                    Dispatcher.RunAsync(
                        CoreDispatcherPriority.Normal, // keep priority note
                        () => DoWork());
                }
            }
            """;

        const string after = """
            using Microsoft.UI.Dispatching;
            using Microsoft.UI.Xaml.Controls;
            using Windows.UI.Core;

            class MyPage : Page
            {
                void DoWork() { }

                void Update()
                {
                    DispatcherQueue.TryEnqueue(
                        () =>
                        {
                            DoWork();
                        });

                    DispatcherQueue.TryEnqueue(
                        DispatcherQueuePriority.Normal, // keep priority note
                        () => DoWork());
                }
            }
            """;

        var fixedFiles = await new CodeFixTest<UwpApiAnalyzer, DispatcherCodeFixProvider>()
            .WithProject("App", ("Test0.cs", before), ("Stubs.cs", WinUiStubs))
            .RunFixAllAsync(FixAllScope.Document, "App", "Test0.cs", DispatcherCodeFixProvider.EquivalenceKey);

        Assert.Equal(after, fixedFiles[("App", "Test0.cs")]);
    }

    [Fact]
    public async Task DoesNotOfferRunAsyncFixInsideExpressionTreeLambda()
    {
        const string before = """
            using System;
            using System.Linq.Expressions;
            using Microsoft.UI.Xaml.Controls;
            using Windows.UI.Core;

            class MyPage : Page
            {
                void DoWork() { }

                void Update()
                {
                    Expression<Action> e = () => Dispatcher.RunAsync(CoreDispatcherPriority.Normal, DoWork);
                    _ = e;
                }
            }
            """;

        var result = await new CodeFixTest<UwpApiAnalyzer, DispatcherCodeFixProvider>()
            .WithSource(before, "Test0.cs")
            .WithSource(WinUiStubs, "Stubs.cs")
            .RunSingleFixAsync();

        Assert.DoesNotContain(result.OfferedActions, a => a.Title == DispatcherCodeFixProvider.RunAsyncCodeFixTitle);
    }

    [Fact]
    public void EnsureUsingDirectiveKeepsDefineHeaderAboveExternAlias()
    {
        const string before = """
            #define FEATURE
            extern alias Legacy;

            namespace MyApp { class MyPage { } }
            """;

        const string expected = """
            #define FEATURE
            extern alias Legacy;
            using Microsoft.UI.Dispatching;


            namespace MyApp { class MyPage { } }
            """;

        var root = Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree
            .ParseText(before, cancellationToken: TestContext.Current.CancellationToken)
            .GetRoot(TestContext.Current.CancellationToken);
        var updatedRoot = CodeFixHelpers.EnsureUsingDirective(root, CodeFixHelpers.DispatchingNamespace);
        var updatedText = updatedRoot.ToFullString();

        Assert.Equal(expected, updatedText);
        var syntaxDiagnostics = Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree
            .ParseText(updatedText, cancellationToken: TestContext.Current.CancellationToken)
            .GetDiagnostics(TestContext.Current.CancellationToken);
        Assert.DoesNotContain(
            syntaxDiagnostics,
            d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error);
    }

    [Fact]
    public async Task DoesNotOfferFixWhenDerivedTypeShadowsDispatcherQueue()
    {
        const string before = """
            using Microsoft.UI.Dispatching;
            using Microsoft.UI.Xaml.Controls;
            using Windows.UI.Core;

            class MyPage : Page
            {
                private readonly DispatcherQueue _otherQueue = new DispatcherQueue();
                public new DispatcherQueue DispatcherQueue => _otherQueue;

                bool Check() => Dispatcher.HasThreadAccess;
                void Update() => Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () => { });
            }
            """;

        var test = new CodeFixTest<UwpApiAnalyzer, DispatcherCodeFixProvider>()
            .WithSource(before, "Test0.cs")
            .WithSource(WinUiStubs, "Stubs.cs");

        var hasThreadAccessResult = await test.RunSingleFixAsync(diagnosticIndex: 0);
        var runAsyncResult = await test.RunSingleFixAsync(diagnosticIndex: 1);

        Assert.Equal(2, hasThreadAccessResult.InitialDiagnostics.Length);
        Assert.Empty(hasThreadAccessResult.OfferedActions);
        Assert.Empty(runAsyncResult.OfferedActions);
    }

    [Fact]
    public async Task RunAsyncFixQualifiesPriorityWhenDispatchingUsingIsInsideConditionalDirective()
    {
        const string before = """
            #if true
            using Microsoft.UI.Dispatching;
            #endif
            using Microsoft.UI.Xaml.Controls;
            using Windows.UI.Core;

            class MyPage : Page
            {
                void Update()
                {
                    Dispatcher.RunAsync(CoreDispatcherPriority.High, () => { });
                }
            }
            """;

        const string after = """
            #if true
            using Microsoft.UI.Dispatching;
            #endif
            using Microsoft.UI.Xaml.Controls;
            using Windows.UI.Core;

            class MyPage : Page
            {
                void Update()
                {
                    DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.High, () => { });
                }
            }
            """;

        var result = await new CodeFixTest<UwpApiAnalyzer, DispatcherCodeFixProvider>()
            .WithSource(before, "Test0.cs")
            .WithSource(WinUiStubs, "Stubs.cs")
            .RunSingleFixAsync(expectedTitle: DispatcherCodeFixProvider.RunAsyncCodeFixTitle);

        Assert.Equal(after, result.UpdatedSource);
        Assert.Empty(result.RemainingDiagnostics);
    }

    [Fact]
    public async Task DoesNotOfferRunAsyncFixInsideNestedExpressionTreeLambda()
    {
        const string before = """
            using System;
            using System.Linq.Expressions;
            using Microsoft.UI.Xaml.Controls;
            using Windows.UI.Core;

            class MyPage : Page
            {
                void DoWork() { }

                void Update()
                {
                    Expression<Func<Action>> e = () => () => Dispatcher.RunAsync(CoreDispatcherPriority.Normal, DoWork);
                    _ = e;
                }
            }
            """;

        var result = await new CodeFixTest<UwpApiAnalyzer, DispatcherCodeFixProvider>()
            .WithSource(before, "Test0.cs")
            .WithSource(WinUiStubs, "Stubs.cs")
            .RunSingleFixAsync();

        Assert.DoesNotContain(result.OfferedActions, a => a.Title == DispatcherCodeFixProvider.RunAsyncCodeFixTitle);
    }

    [Fact]
    public async Task RunAsyncFixUsesGlobalPrefixWhenMicrosoftIdentifierIsShadowed()
    {
        const string before = """
            using Microsoft.UI.Xaml.Controls;
            using Windows.UI.Core;

            class MyPage : Page
            {
                private sealed class DispatcherQueuePriority { }

                void Update(object Microsoft)
                {
                    _ = Microsoft;
                    Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.High, () => { });
                    Dispatcher.RunAsync(CoreDispatcherPriority.Low, () => { });
                }
            }
            """;

        const string after = """
            using Microsoft.UI.Xaml.Controls;
            using Windows.UI.Core;

            class MyPage : Page
            {
                private sealed class DispatcherQueuePriority { }

                void Update(object Microsoft)
                {
                    _ = Microsoft;
                    DispatcherQueue.TryEnqueue(global::Microsoft.UI.Dispatching.DispatcherQueuePriority.High, () => { });
                    DispatcherQueue.TryEnqueue(global::Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => { });
                }
            }
            """;

        var fixedFiles = await new CodeFixTest<UwpApiAnalyzer, DispatcherCodeFixProvider>()
            .WithProject("App", ("Test0.cs", before), ("Stubs.cs", WinUiStubs))
            .RunFixAllAsync(FixAllScope.Document, "App", "Test0.cs", DispatcherCodeFixProvider.EquivalenceKey);

        Assert.Equal(after, fixedFiles[("App", "Test0.cs")]);
    }

    [Fact]
    public async Task RunAsyncFixQualifiesPriorityWhenGlobalUsingIsInsideConditionalDirective()
    {
        const string globalUsings = """
            #if true
            global using Microsoft.UI.Dispatching;
            #endif
            """;

        const string before = """
            using Microsoft.UI.Xaml.Controls;
            using Windows.UI.Core;

            class MyPage : Page
            {
                void Update()
                {
                    Dispatcher.RunAsync(CoreDispatcherPriority.High, () => { });
                }
            }
            """;

        const string after = """
            using Microsoft.UI.Xaml.Controls;
            using Windows.UI.Core;

            class MyPage : Page
            {
                void Update()
                {
                    DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.High, () => { });
                }
            }
            """;

        var result = await new CodeFixTest<UwpApiAnalyzer, DispatcherCodeFixProvider>()
            .WithSource(before, "Test0.cs")
            .WithSource(globalUsings, "GlobalUsings.cs")
            .WithSource(WinUiStubs, "Stubs.cs")
            .RunSingleFixAsync(expectedTitle: DispatcherCodeFixProvider.RunAsyncCodeFixTitle);

        Assert.Equal(after, result.UpdatedSource);
        Assert.Empty(result.RemainingDiagnostics);
    }

    [Fact]
    public async Task RunAsyncFixQualifiesPriorityWhenNamespaceUsingIsInsideConditionalDirective()
    {
        const string before = """
            namespace MyApp
            {
            #if true
                using Microsoft.UI.Dispatching;
            #endif
                using Microsoft.UI.Xaml.Controls;
                using Windows.UI.Core;

                class MyPage : Page
                {
                    void Update()
                    {
                        Dispatcher.RunAsync(CoreDispatcherPriority.High, () => { });
                    }
                }
            }
            """;

        const string after = """
            namespace MyApp
            {
            #if true
                using Microsoft.UI.Dispatching;
            #endif
                using Microsoft.UI.Xaml.Controls;
                using Windows.UI.Core;

                class MyPage : Page
                {
                    void Update()
                    {
                        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.High, () => { });
                    }
                }
            }
            """;

        var result = await new CodeFixTest<UwpApiAnalyzer, DispatcherCodeFixProvider>()
            .WithSource(before, "Test0.cs")
            .WithSource(WinUiStubs, "Stubs.cs")
            .RunSingleFixAsync(expectedTitle: DispatcherCodeFixProvider.RunAsyncCodeFixTitle);

        Assert.Equal(after, result.UpdatedSource);
        Assert.Empty(result.RemainingDiagnostics);
    }

    [Fact]
    public async Task DoesNotOfferRunAsyncFixWhenDelegateWrapperContainsComment()
    {
        const string before = """
            using Microsoft.UI.Xaml.Controls;
            using Windows.UI.Core;

            class MyPage : Page
            {
                void DoWork() { }

                void Update()
                {
                    Dispatcher.RunAsync(CoreDispatcherPriority.Normal, new DispatchedHandler(/* UI update */ DoWork));
                    Dispatcher.RunAsync(CoreDispatcherPriority.Normal, (DispatchedHandler /* cast note */)DoWork);
                }
            }
            """;

        var test = new CodeFixTest<UwpApiAnalyzer, DispatcherCodeFixProvider>()
            .WithSource(before, "Test0.cs")
            .WithSource(WinUiStubs, "Stubs.cs");

        var first = await test.RunSingleFixAsync(diagnosticIndex: 0);
        var second = await test.RunSingleFixAsync(diagnosticIndex: 1);

        Assert.DoesNotContain(first.OfferedActions, a => a.Title == DispatcherCodeFixProvider.RunAsyncCodeFixTitle);
        Assert.DoesNotContain(second.OfferedActions, a => a.Title == DispatcherCodeFixProvider.RunAsyncCodeFixTitle);
    }

    [Fact]
    public async Task DoesNotOfferRunAsyncFixWhenReorderedNamedArgumentsHaveCommentOnComma()
    {
        const string before = """
            using Microsoft.UI.Dispatching;
            using Microsoft.UI.Xaml.Controls;
            using Windows.UI.Core;

            class MyPage : Page
            {
                void Work() { }

                void Update()
                {
                    Dispatcher.RunAsync(
                        agileCallback: () => Work(), // note
                        priority: CoreDispatcherPriority.High);
                }
            }
            """;

        var result = await new CodeFixTest<UwpApiAnalyzer, DispatcherCodeFixProvider>()
            .WithSource(before, "Test0.cs")
            .WithSource(WinUiStubs, "Stubs.cs")
            .RunSingleFixAsync();

        Assert.DoesNotContain(result.OfferedActions, a => a.Title == DispatcherCodeFixProvider.RunAsyncCodeFixTitle);
    }
}
