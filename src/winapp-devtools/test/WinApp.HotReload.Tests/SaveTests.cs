// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

namespace WinApp.HotReload.Tests;

[TestClass]
public sealed class SaveTests
{
    private DirectoryInfo _root = null!;
    private string _app = null!;
    private RecordingEngine _engine = null!;
    private Save _save = null!;

    [TestInitialize]
    public void SetUp()
    {
        _root = Directory.CreateTempSubdirectory("winapp-save-");
        _app = Path.Combine(_root.FullName, "App", "App.csproj");
        var library = Path.Combine(_root.FullName, "Core", "Core.csproj");
        var capture = Path.Combine(_root.FullName, "capture");
        Directory.CreateDirectory(Path.GetDirectoryName(_app)!);
        Directory.CreateDirectory(Path.GetDirectoryName(library)!);
        Directory.CreateDirectory(capture);
        File.WriteAllLines(Path.Combine(capture, "projects.txt"), [library]);
        _engine = new RecordingEngine();
        _save = new Save(_engine, new ProjectGraph(_app, capture));
    }

    [TestCleanup]
    public void TearDown() => _root.Delete(recursive: true);

    private string Write(string relative, string text)
    {
        var path = Path.Combine(_root.FullName, relative);
        File.WriteAllText(path, text);
        return path;
    }

    [TestMethod]
    public async Task AppCodeGoesThroughTheEngine()
    {
        var page = Write(@"App\Page.cs", "class Page {}");

        var result = await _save.RunAsync([page, _app], CancellationToken.None);

        Assert.AreEqual(Outcome.Applied, result.Outcome);
        CollectionAssert.AreEqual(new[] { page, _app }, _engine.Files.ToArray());
    }

    [TestMethod]
    public async Task XamlOnStockWinUISaysItNeedsARestartWithoutRestarting()
    {
        var xaml = Write(@"App\Page.xaml", "<Page><Grid></Page>");

        var result = await _save.RunAsync([xaml], CancellationToken.None);

        Assert.AreEqual(new SaveResult(Outcome.NotApplied, "Page.xaml: XAML changes need a restart on this WinUI version (press Ctrl+R)"), result);
        Assert.AreEqual(0, _engine.Files.Count);
    }

    [TestMethod]
    public async Task XamlSavedWithCodeAppliesTheCodeAndNotesTheXaml()
    {
        var page = Write(@"App\Page.cs", "class Page {}");
        var xaml = Write(@"App\Page.xaml", "<Page />");

        var result = await _save.RunAsync([page, xaml], CancellationToken.None);

        Assert.AreEqual(Outcome.Applied, result.Outcome);
        Assert.AreEqual("Page.cs", result.Detail);
        CollectionAssert.AreEqual(new[] { "Page.xaml: XAML changes need a restart on this WinUI version (press Ctrl+R)" }, result.Notes!.ToArray());
        CollectionAssert.AreEqual(new[] { page }, _engine.Files.ToArray());
    }

    [TestMethod]
    [DataRow("InitializeComponent", true)]
    [DataRow("Banner", true)]
    [DataRow("Baner", false)]
    public async Task CodeThatNeedsUncompiledXamlSaysToRestart(string name, bool uncompiled)
    {
        Write(@"App\Page.xaml", "<Page><TextBlock x:Name=\"Banner\" /></Page>");
        var code = Write(@"App\Page.xaml.cs", "partial class Page {}");
        var error = $"Page.xaml.cs(9,13): CS0103: The name '{name}' does not exist in the current context";
        _engine.Result = new CSharpResult(CSharpOutcome.Error, error);

        var result = await _save.RunAsync([code], CancellationToken.None);

        Assert.AreEqual(uncompiled
            ? new SaveResult(Outcome.NotApplied, "Page.xaml.cs: new XAML isn't compiled on this WinUI version (press Ctrl+R to restart)")
            : new SaveResult(Outcome.Error, error), result);
    }

    [TestMethod]
    public async Task BuildsGeneratedCodeNoLongerMatchingXamlSavedSinceTheBuildSaysToRestart()
    {
        // The handler was renamed in both files after the build: only a rebuild compiles the new XAML (RW-006).
        Directory.CreateDirectory(Path.Combine(_root.FullName, @"App\obj\x64\Debug\Views"));
        Directory.CreateDirectory(Path.Combine(_root.FullName, @"App\Views"));
        Write(@"App\obj\x64\Debug\Views\Page.g.cs", "case 2: // Page.xaml line 1\n  Click += OnHello;");
        Directory.CreateDirectory(Path.Combine(_root.FullName, @"capture\src\Views"));
        Write(@"capture\src\Views\Page.xaml", "<Page><Button Click=\"OnHello\" /></Page>");
        Write(@"App\Views\Page.xaml", "<Page><Button Click=\"OnHello2\" /></Page>");
        var code = Write(@"App\Views\Page.xaml.cs", "partial class Page { void OnHello2() {} }");
        _engine.Result = new CSharpResult(CSharpOutcome.Error,
            @"obj\x64\Debug\Views\Page.g.cs(2,21): CS1061: 'Page' does not contain a definition for 'OnHello'");

        var result = await _save.RunAsync([code], CancellationToken.None);

        Assert.AreEqual(new SaveResult(Outcome.NotApplied, @"Views\Page.xaml: XAML changes need a restart on this WinUI version (press Ctrl+R)"), result);
    }

    [TestMethod]
    public async Task ARenameInCodeAloneIsReportedAtTheXamlLineThatStillUsesTheOldName()
    {
        // RW-015: the XAML is as the build compiled it (Click="OnHello"), so a restart couldn't fix this: the code
        // doesn't build. This used to say "XAML changes need a restart (press Ctrl+R)", and Ctrl+R left no app.
        Directory.CreateDirectory(Path.Combine(_root.FullName, @"App\obj\x64\Debug\Views"));
        Directory.CreateDirectory(Path.Combine(_root.FullName, @"App\Views"));
        Write(@"App\obj\x64\Debug\Views\Page.g.cs", "case 2: // Page.xaml line 1\n  Click += OnHello;");
        Directory.CreateDirectory(Path.Combine(_root.FullName, @"capture\src\Views"));
        Write(@"capture\src\Views\Page.xaml", "<Page><Button Click=\"OnHello\" /></Page>");
        // Saved again unchanged after the build (an editor's Save All): still as built.
        Write(@"App\Views\Page.xaml", "<Page><Button Click=\"OnHello\" /></Page>");
        var code = Write(@"App\Views\Page.xaml.cs", "partial class Page { void OnHello2() {} }");
        _engine.Result = new CSharpResult(CSharpOutcome.Error,
            @"obj\x64\Debug\Views\Page.g.cs(2,21): CS1061: 'Page' does not contain a definition for 'OnHello'");

        var result = await _save.RunAsync([code], CancellationToken.None);

        Assert.AreEqual(new SaveResult(Outcome.Waiting,
            @"Views\Page.xaml(1): CS1061: 'Page' does not contain a definition for 'OnHello' (the XAML uses code that isn't there yet)"), result);
    }

    [TestMethod]
    public async Task ADeletedCodeFileRestartsWithAReasonWithoutReachingTheEngine()
    {
        var gone = Path.Combine(_root.FullName, @"App\Helper.cs");

        var result = await _save.RunAsync([gone], CancellationToken.None);

        Assert.AreEqual(new SaveResult(Outcome.Restart, "Helper.cs was deleted; it takes effect when the app is rebuilt") { UntilRestart = true }, result);
        Assert.AreEqual(0, _engine.Files.Count);
    }

    [TestMethod]
    public async Task LibraryCodeGoesThroughTheEngine()
    {
        var greeter = Write(@"Core\Greeter.cs", "class Greeter {}");

        var result = await _save.RunAsync([greeter], CancellationToken.None);

        Assert.AreEqual(Outcome.Applied, result.Outcome);
        CollectionAssert.AreEqual(new[] { greeter }, _engine.Files.ToArray());
    }

    [TestMethod]
    public void LibrarySourcesAsBuiltAreReadFromTheLibrarysOwnRecord()
    {
        var build = Path.Combine(_root.FullName, "capture", "projects", "Core-net10.0-1");
        Directory.CreateDirectory(build);
        File.WriteAllText(Path.Combine(build, "project.txt"), Path.Combine(_root.FullName, "Core", "Core.csproj"));
        File.WriteAllText(Path.Combine(build, "csc.rsp"), "/noconfig");

        var graph = new ProjectGraph(_app, Path.Combine(_root.FullName, "capture"));

        Assert.AreEqual(Path.Combine(build, "src", "Greeter.cs"), graph.AsBuiltCopy(Path.Combine(_root.FullName, "Core", "Greeter.cs")));
        Assert.AreEqual(Path.Combine(_root.FullName, "capture", "src", "Page.cs"), graph.AsBuiltCopy(Path.Combine(_root.FullName, "App", "Page.cs")));
    }
    [TestMethod]
    public async Task ASourceGeneratorSaveRestartsWithAReasonInsteadOfSayingUnchanged()
    {
        // A sibling project the app compiles with (OutputItemType="Analyzer"): its build is recorded too, but the app
        // doesn't reference its assembly.
        var generator = Path.Combine(_root.FullName, "Gen", "Gen.csproj");
        Directory.CreateDirectory(Path.GetDirectoryName(generator)!);
        File.WriteAllLines(Path.Combine(_root.FullName, "capture", "generators.txt"), [generator]);
        var save = new Save(_engine, new ProjectGraph(_app, Path.Combine(_root.FullName, "capture")));
        var source = Write(@"Gen\ControlInfo.cs", "class ControlInfo {}");

        var result = await save.RunAsync([source], CancellationToken.None);

        Assert.AreEqual(new SaveResult(Outcome.Restart, @"..\Gen\ControlInfo.cs: Gen is a source generator or analyzer the app uses; the change takes effect when the app is rebuilt") { UntilRestart = true }, result);
        Assert.AreEqual(0, _engine.Files.Count);
    }

    [TestMethod]
    public async Task LibraryProjectFileRestartsAndNamesTheLibrary()
    {
        var project = Write(@"Core\Core.csproj", "<Project />");

        var result = await _save.RunAsync([project], CancellationToken.None);

        Assert.AreEqual(new SaveResult(Outcome.Restart, @"..\Core\Core.csproj: edits to Core, a project the app references, take effect when the app restarts") { UntilRestart = true }, result);
        Assert.AreEqual(0, _engine.Files.Count);
    }

    [TestMethod]
    public async Task LibraryXamlOnStockWinUISaysItNeedsARestartWithoutRestarting()
    {
        var badge = Write(@"Core\Badge.xaml", "<UserControl />");

        var result = await _save.RunAsync([badge], CancellationToken.None);

        Assert.AreEqual(new SaveResult(Outcome.NotApplied, @"..\Core\Badge.xaml: XAML changes need a restart on this WinUI version (press Ctrl+R)"), result);
    }

    [TestMethod]
    public async Task APackageChangeNeedsARestartRightAwayWithoutARestore()
    {
        // T1-008 (campaign 2): a package can bring native code, XAML resources or build targets the running app can't
        // load, and reading its assets needs a restore that took 90 s; "applied" was a false success.
        static string Project(string packages) => $"<Project Sdk=\"Microsoft.NET.Sdk\"><ItemGroup>{packages}</ItemGroup></Project>";
        const string Mvvm = """<PackageReference Include="CommunityToolkit.Mvvm" Version="8.4.0" />""";
        Write(@"App\App.csproj", Project(Mvvm));
        var save = new Save(_engine, new ProjectGraph(_app, Path.Combine(_root.FullName, "capture")));

        Write(@"App\App.csproj", Project(Mvvm + """<PackageReference Include="WinUI.TableView" Version="1.3.0" />"""));
        var added = await save.RunAsync([_app], CancellationToken.None);

        Assert.AreEqual(new SaveResult(Outcome.Restart, "App.csproj: package references changed (WinUI.TableView); packages take effect when the app is rebuilt") { UntilRestart = true }, added);
        Assert.AreEqual(0, _engine.Files.Count, "nothing was restored or loaded");

        // Back to the packages the app started with: the project file goes to the engine as before.
        Write(@"App\App.csproj", Project(Mvvm));
        Assert.AreEqual(Outcome.Applied, (await save.RunAsync([_app], CancellationToken.None)).Outcome);
    }
    private sealed class RecordingEngine : ICSharpEngine
    {
        public List<string> Files { get; } = [];

        public CSharpResult Result { get; set; } = new(CSharpOutcome.Applied);

        public Task<CSharpResult> ApplyAsync(CSharpChange change, CancellationToken cancellationToken)
        {
            Files.AddRange(change.Files);
            return Task.FromResult(Result);
        }

        public Task<byte[]?> AppImageAsync(IReadOnlyList<string> files, CancellationToken cancellationToken, string? library = null) => Task.FromResult<byte[]?>(null);

        public bool Has(string path, string text) => false;
    }
}
