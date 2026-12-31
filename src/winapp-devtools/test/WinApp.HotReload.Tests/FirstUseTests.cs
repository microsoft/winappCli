// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;

namespace WinApp.HotReload.Tests;

/// <summary>
/// Q20: a new object field on a class the app already made (a service, a view model) is set up the first time an
/// existing object uses it, instead of restarting the app. An object that existed before the save is simulated by
/// setting the field to null, which is what .NET gives an object that existed when the field was added.
/// </summary>
[TestClass]
public sealed class FirstUseTests
{
    private const string Before = "class Service { public int Count() => 0; }";

    private static async Task<(FirstUse FirstUse, Solution Solution, string? Restart)> GuardAsync(string after)
    {
        using var workspace = new AdhocWorkspace();
        var project = workspace.AddProject(ProjectInfo.Create(ProjectId.CreateNewId(), VersionStamp.Create(), "App", "App", LanguageNames.CSharp,
            compilationOptions: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary),
            parseOptions: new CSharpParseOptions(LanguageVersion.CSharp14),
            metadataReferences: Basic.Select(path => MetadataReference.CreateFromFile(path)), filePath: @"C:\app\App.csproj"));
        var document = workspace.AddDocument(DocumentInfo.Create(DocumentId.CreateNewId(project.Id), "Service.cs",
            loader: TextLoader.From(TextAndVersion.Create(SourceText.From(Before), VersionStamp.Create())), filePath: @"C:\app\Service.cs"));
        var committed = workspace.CurrentSolution;
        var firstUse = new FirstUse();
        var (solution, restart) = await firstUse.GuardAsync(committed.WithDocumentText(document.Id, SourceText.From(after)), committed, CancellationToken.None);
        return (firstUse, solution, restart);
    }

    private static IEnumerable<string> Basic => ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
        .Where(p => Path.GetFileName(p) is "System.Private.CoreLib.dll" or "System.Runtime.dll" or "System.Collections.dll" or "System.Threading.dll" or "System.Runtime.CompilerServices.Unsafe.dll" or "System.Linq.Expressions.dll");

    private static object Make(Solution solution, out Type type)
    {
        var compilation = solution.Projects.Single().GetCompilationAsync().Result!;
        using var stream = new MemoryStream();
        var emit = compilation.Emit(stream);
        Assert.IsTrue(emit.Success, string.Join("\n", emit.Diagnostics));
        type = Assembly.Load(stream.ToArray()).GetType("Service")!;
        return Activator.CreateInstance(type, nonPublic: true)!;
    }

    [TestMethod]
    public async Task AnObjectThatExistedSetsTheFieldUpOnceWhenItFirstUsesIt()
    {
        var (firstUse, solution, restart) = await GuardAsync("""
            class Service
            {
                private readonly System.Collections.Generic.List<int> _items = new();
                public int Count() { _items.Add(1); lock (_items) { } return int.Parse($"{this._items.Count}"); }
            }
            """);

        Assert.IsNull(restart);
        Assert.IsTrue(firstUse.Has("Service._items"));
        var existing = Make(solution, out var type);
        var field = type.GetField("_items", BindingFlags.Instance | BindingFlags.NonPublic)!;
        field.SetValue(existing, null);
        Assert.AreEqual(1, type.GetMethod("Count")!.Invoke(existing, null), "made on first use");
        Assert.AreEqual(2, type.GetMethod("Count")!.Invoke(existing, null), "and kept");

        var made = Activator.CreateInstance(type, nonPublic: true)!;
        var fromConstructor = field.GetValue(made);
        Assert.AreEqual(1, type.GetMethod("Count")!.Invoke(made, null));
        Assert.AreSame(fromConstructor, field.GetValue(made), "an object made after the save keeps what its constructor made");
    }

    [TestMethod]
    public async Task AGetOnlyPropertyIsSetUpInItsGetter()
    {
        var (_, solution, restart) = await GuardAsync("class Service { public System.Collections.Generic.List<int> Items { get; } = new(); public int Count() => Items.Count; }");

        Assert.IsNull(restart);
        var existing = Make(solution, out var type);
        type.GetField("<Items>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(existing, null);
        Assert.IsNotNull(type.GetProperty("Items")!.GetValue(existing));
    }

    [TestMethod]
    [DataRow("private System.Collections.Generic.List<int> _items = new(); public void Reset() => _items = new();", DisplayName = "Assigned after its declaration: null could be a value")]
    [DataRow("private System.Collections.Generic.List<int> _items = new(); public int Other(Service s) => s._items.Count;", DisplayName = "Another object's field")]
    [DataRow("public System.Collections.Generic.List<int> _items { get; } = new(); public Service() { _items = null!; }", DisplayName = "A property its constructor sets")]
    [DataRow("private readonly System.Collections.Generic.List<int> _items = new(); public object Tree() { System.Linq.Expressions.Expression<System.Func<int>> e = () => _items.Count; return e; }", DisplayName = "A read in an expression tree")]
    public async Task AReadThatCantBeGuardedRestarts(string members)
    {
        var (_, _, restart) = await GuardAsync($"class Service {{ {members} }}");

        StringAssert.Contains(restart, "Service._items is new, and objects that already exist would have it null");
    }

    [TestMethod]
    public async Task TheDevelopersOwnErrorOnAGuardedLineIsTheirsNotARestart()
    {
        var (firstUse, _, restart) = await GuardAsync("class Service { private readonly System.Collections.Generic.List<int> _items = new(); public int Count() => _items.Count + Missing; }");

        Assert.IsNull(restart, "the error is reported as the developer's");
        Assert.IsTrue(firstUse.Has("Service._items"));
    }

    [TestMethod]
    [DataRow("private readonly Helper _helper = new();", DisplayName = "An app type: its constructor is app code")]
    [DataRow("private readonly System.Collections.Generic.List<int> _items = new(Size());", DisplayName = "Not made from constants")]
    [DataRow("private readonly int _count = 3;", DisplayName = "A value type: its default can't tell set up from not")]
    [DataRow("[System.Obsolete] private readonly System.Collections.Generic.List<int> _items = new();", DisplayName = "An attribute (a source generator may read it)")]
    public async Task OutsideTheSafeSetIsNotTaken(string member)
    {
        var (firstUse, _, restart) = await GuardAsync($"class Helper {{ }} class Service {{ {member} static int Size() => 1; }}");

        Assert.IsNull(restart);
        Assert.IsFalse(firstUse.Has("Service._helper") || firstUse.Has("Service._items") || firstUse.Has("Service._count"));
    }
}
