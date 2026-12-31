// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;

namespace WinApp.HotReload.Tests;

[TestClass]
public sealed class EngineTests
{
    private const string Before = """
        class Page
        {
            int Added() => 1; // added this session
            int Other() => 2;
        }
        """;

    [TestMethod]
    [DataRow("int Added() => 1; // edited comment", true, DisplayName = "A comment edit inside a line changes nothing")]
    [DataRow("int  Added()  =>  1; // added this session", true, DisplayName = "Whitespace inside a line changes nothing")]
    [DataRow("// a new line\n    int Added() => 1; // added this session", false, DisplayName = "A new comment line moves code: a real update")]
    [DataRow("int Added() => 3; // added this session", false, DisplayName = "A code change is a real update")]
    public async Task OnlyTriviaChanged(string line, bool expected)
    {
        using var workspace = new AdhocWorkspace();
        var project = workspace.AddProject("App", LanguageNames.CSharp);
        var document = workspace.AddDocument(project.Id, "Page.cs", SourceText.From(Before));
        var edited = document.WithText(SourceText.From(Before.Replace("int Added() => 1; // added this session", line)));

        var changes = edited.Project.Solution.GetChanges(document.Project.Solution).GetProjectChanges();

        Assert.AreEqual(expected, await RoslynEngine.OnlyTriviaChangedAsync(changes, CancellationToken.None));
    }

    [TestMethod]
    public async Task TheAppImageIsReusedUntilTheAppsOwnCodeOrReferencesChange()
    {
        using var workspace = new AdhocWorkspace();
        var project = workspace.AddProject("App", LanguageNames.CSharp);
        var page = workspace.AddDocument(DocumentInfo.Create(DocumentId.CreateNewId(project.Id), "MainPage.xaml.cs",
            loader: TextLoader.From(TextAndVersion.Create(SourceText.From("partial class MainPage { void OnClick() { } }"), VersionStamp.Create())),
            filePath: @"C:\app\MainPage.xaml.cs"));
        var generated = workspace.AddDocument(DocumentInfo.Create(DocumentId.CreateNewId(project.Id), "MainPage.g.cs",
            loader: TextLoader.From(TextAndVersion.Create(SourceText.From("partial class MainPage { object _field1; }"), VersionStamp.Create())),
            filePath: @"C:\app\obj\MainPage.g.cs"));
        static bool IsUser(string? path) => path is not null && !path.Contains(@"\obj\", StringComparison.OrdinalIgnoreCase);
        var solution = workspace.CurrentSolution;
        var key = await RoslynEngine.ImageKeyAsync(solution.GetProject(project.Id)!, IsUser, CancellationToken.None);

        var newMarkup = solution.WithDocumentText(generated.Id, SourceText.From("partial class MainPage { object _field1; object _field2; }"));
        var newCode = solution.WithDocumentText(page.Id, SourceText.From("partial class MainPage { void OnClick() { } void OnOther() { } }"));
        var newReference = solution.AddMetadataReference(project.Id, MetadataReference.CreateFromFile(typeof(object).Assembly.Location));

        Assert.AreEqual(key, await RoslynEngine.ImageKeyAsync(newMarkup.GetProject(project.Id)!, IsUser, CancellationToken.None));
        Assert.AreNotEqual(key, await RoslynEngine.ImageKeyAsync(newCode.GetProject(project.Id)!, IsUser, CancellationToken.None));
        Assert.AreNotEqual(key, await RoslynEngine.ImageKeyAsync(newReference.GetProject(project.Id)!, IsUser, CancellationToken.None));
    }

    [TestMethod]
    public async Task ANewObjectFieldOnAServiceTheAppAlreadyMadeNeedsARestart()
    {
        // T1-002 step 80: a new "_history = new()" stays null in the app's existing singleton, and code reading it crashed the app.
        const string before = """
            namespace Microsoft.UI.Xaml.Controls { public class UserControl { } }
            class Service { }
            class Card : Microsoft.UI.Xaml.Controls.UserControl { }
            """;
        using var workspace = new AdhocWorkspace();
        var project = workspace.AddProject(ProjectInfo.Create(ProjectId.CreateNewId(), VersionStamp.Create(), "App", "App", LanguageNames.CSharp,
            metadataReferences: [MetadataReference.CreateFromFile(typeof(object).Assembly.Location), MetadataReference.CreateFromFile(typeof(List<>).Assembly.Location)]));
        var document = workspace.AddDocument(project.Id, "App.cs", SourceText.From(before));
        var engine = new RoslynEngine(new ProjectGraph(@"C:\app\App.csproj", @"C:\app\capture"), null!, "", workspace, project.Id, workspace.CurrentSolution);
        async Task<List<string>> NotesAsync(string service, string page = "") =>
            await engine.NotesAsync([], document.Project, document.WithText(SourceText.From(before
                .Replace("class Service { }", $"class Service {{ {service} }}").Replace("Controls.UserControl { }", $"Controls.UserControl {{ {page} }}"))).Project, CancellationToken.None);

        StringAssert.EndsWith((await NotesAsync("System.Collections.Generic.List<int> _history = new();")).Single(),
            "Service._history is new, and objects that already exist would have it null; it takes effect when the app restarts");
        StringAssert.EndsWith((await NotesAsync("public string Title { get; set; } = \"t\";")).Single(), "starts at its default in objects created before this save", "a null string shows as empty");
        StringAssert.EndsWith((await NotesAsync("int _count = 3;")).Single(), "starts at its default in objects created before this save");
        StringAssert.StartsWith((await NotesAsync("public object? Series { get; } public Service() { Series = new object(); }")).Single(),
            "Service.Series is new and set in its constructor, which objects created before this save don't run again", "step 87: its chart stays empty");
        StringAssert.EndsWith((await NotesAsync("", "System.Collections.Generic.List<int> _items = new();")).Single(), "starts at its default in objects created before this save",
            "a page or control is made again");
    }

    [TestMethod]
    public void TheXamlCompilersGeneratedCodeIsReadFromTheBuildsCopy()
    {
        // T2-003: generated files in obj are read from the capture (an editor's design-time build empties obj's).
        var graph = new ProjectGraph(@"C:\app\App.csproj", @"C:\app\capture");

        Assert.AreEqual(@"C:\app\capture\src\obj\Debug\win-x64\ContactsPage.g.cs", graph.AsBuiltCopy(@"C:\app\obj\Debug\win-x64\ContactsPage.g.cs"));
    }

    [TestMethod]
    public async Task ASaveThatOnlyChangesGeneratedChecksumsLetsTheOldCodeGo()
    {
        // A text change in XAML changes only the #pragma checksum line of the page's two generated files (T2-001).
        using var workspace = new AdhocWorkspace();
        var project = workspace.AddProject("App", LanguageNames.CSharp);
        string[] paths = [@"C:\app\obj\MainPage.g.cs", @"C:\app\obj\MainPage.i.g.cs"];
        foreach (var path in paths)
        {
            workspace.AddDocument(DocumentInfo.Create(DocumentId.CreateNewId(project.Id), Path.GetFileName(path),
                loader: TextLoader.From(TextAndVersion.Create(SourceText.From(Generated(path, 0)), VersionStamp.Create())), filePath: path));
        }
        var solution = workspace.CurrentSolution;
        // The engine's warm-up compiles the app before the first save.
        await solution.GetProject(project.Id)!.GetCompilationAsync();
        var engine = new RoslynEngine(new ProjectGraph(@"C:\app\App.csproj", @"C:\app\capture"), null!, "", workspace, project.Id, solution);

        var first = await SaveAsync(engine, paths, 1);
        for (var i = 2; i <= 5; i++)
        {
            await SaveAsync(engine, [paths[i % 2]], i);
        }
        Assert.IsTrue(engine.Has(paths[0], Generated(paths[0], 4)));
        Assert.IsTrue(engine.Has(paths[1], Generated(paths[1], 5)));
        Assert.IsFalse(engine.Has(paths[0], Generated(paths[0], 1)));
        // Roslyn holds a new document text strongly until a queued background task saves it to temporary storage, and
        // weakly after that: under load, that task may not have run yet. A text the engine still keeps stays alive.
        for (var waited = 0; waited < 5000 && first.IsAlive; waited += 50)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            if (first.IsAlive)
            {
                await Task.Delay(50);
            }
        }

        Assert.IsFalse(first.IsAlive, "the first save's generated code is still kept after four more saves");

        // The next update must carry both files forward, even when it makes no change of its own.
        var next = await engine.ApplyAsync(new CSharpChange([], new Dictionary<string, string>()), CancellationToken.None);
        Assert.AreEqual(CSharpOutcome.Unchanged, next.Outcome);
        Assert.IsTrue(engine.Has(paths[0], Generated(paths[0], 4)));
        Assert.IsTrue(engine.Has(paths[1], Generated(paths[1], 5)));
    }

    private static string Generated(string path, int checksum) =>
        $"#pragma checksum \"C:\\app\\MainPage.xaml\" \"{{8829d00f-11b8-4213-878b-770e8597ac16}}\" \"{checksum:X64}\"\n" +
        $"partial class MainPage {{ void {Path.GetFileName(path).Replace(".", "_")}() {{ }} }}\n";

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static async Task<WeakReference> SaveAsync(RoslynEngine engine, string[] paths, int checksum)
    {
        var generated = paths.ToDictionary(p => p, p => Generated(p, checksum));
        var result = await engine.ApplyAsync(new CSharpChange([], generated), CancellationToken.None);
        Assert.AreEqual(CSharpOutcome.Unchanged, result.Outcome);
        return new WeakReference(generated[paths[0]]);
    }

    [TestMethod]
    public void TheWarmUpAddsAMethodToTheAppsFirstPartialClass()
    {
        var page = CSharpSyntaxTree.ParseText("namespace App.Views;\npublic sealed partial class MainPage : System.Object { }", path: @"C:\app\Views\MainPage.xaml.cs");
        var generated = CSharpSyntaxTree.ParseText("namespace App.Views { partial class Other { } }", path: @"C:\app\obj\Other.g.cs");
        var compilation = CSharpCompilation.Create("App", [generated, page], [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        var edit = RoslynEngine.WarmUpEdit(compilation, path => path is not null && !path.Contains(@"\obj\", StringComparison.Ordinal), CancellationToken.None);

        Assert.AreEqual("namespace App.Views { partial class MainPage { private static int WinAppHotReloadWarmUp() => 1; } }", edit);
        Assert.IsFalse(compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText(edit)).GetDiagnostics().Any(d => d.Severity == DiagnosticSeverity.Error));
    }

    [TestMethod]
    [DataRow("partial", "OnChanged", true, DisplayName = "In a partial class: inside it, so a private callback resolves")]
    [DataRow("", "global::App.Views.Outer.Card.OnChanged", true, DisplayName = "In a class that isn't partial, qualified as generated code is: a class of its own")]
    [DataRow("", "OnChanged", false, DisplayName = "In a class that isn't partial, a callback by its short name: it doesn't compile (a restart)")]
    public void ANewStaticFieldIsSetUpByAHiddenMethod(string partial, string callback, bool compiles)
    {
        // Callbacks comes from a using inside the namespace, which the hidden code needs too.
        var source = $$"""
            namespace App.Views
            {
                using Callbacks = System.Action;
                public {{partial}} class Outer
                {
                    public {{partial}} class Card
                    {
                        public static readonly Callbacks Changed = {{callback}};
                        {{(partial.Length > 0 ? "private" : "internal")}} static void OnChanged() { }
                    }
                }
            }
            """;
        var tree = CSharpSyntaxTree.ParseText(source);
        var compilation = CSharpCompilation.Create("App", [tree], [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var declarator = tree.GetRoot().DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.VariableDeclaratorSyntax>().Single();
        var field = (IFieldSymbol)compilation.GetSemanticModel(tree).GetDeclaredSymbol(declarator)!;

        var hidden = CSharpSyntaxTree.ParseText(RoslynEngine.InitializerDocument(declarator, field, "WinAppHotReloadInit1"));
        var errors = compilation.AddSyntaxTrees(hidden).GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();

        Assert.AreEqual(compiles, errors.Count == 0, string.Join("\n", errors));
    }
    [TestMethod]
    public void AnSdkWithoutTheHotReloadServiceSaysSo()
    {
        var sdk = Directory.CreateTempSubdirectory("winapp-sdk9-");
        try
        {
            Directory.CreateDirectory(Path.Combine(sdk.FullName, "Roslyn", "bincore"));
            File.WriteAllText(Path.Combine(sdk.FullName, "Roslyn", "bincore", "Microsoft.CodeAnalysis.dll"), "");

            var reason = HotReloadApi.Register(sdk.FullName, "9.0.308");

            Assert.AreEqual("C# hot reload isn't supported on .NET SDK 9.0.308 yet (it has no dotnet-watch hot reload service; " +
                ".NET SDK 10.0.100 or later has one), so C# saves need a restart", reason);
        }
        finally
        {
            sdk.Delete(recursive: true);
        }
    }
}
