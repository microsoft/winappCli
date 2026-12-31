// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;

namespace WinApp.HotReload.Tests;

/// <summary>
/// Q20: a new member with an initializer on a class the app already made (a service, a view model) is set up the first
/// time an existing object uses it, instead of restarting the app. An object that existed before the save is simulated
/// by clearing its marker and the member, which is what .NET gives an object that existed when both were added.
/// </summary>
[TestClass]
public sealed class FirstUseTests
{
    private const string Before = "class Service { public int Count() => 0; }";

    /// <summary>A session: each save is guarded against the last accepted one, as the engine does.</summary>
    private sealed class Session : IDisposable
    {
        private readonly AdhocWorkspace _workspace = new();
        private readonly DocumentId _document;

        public Session()
        {
            var project = _workspace.AddProject(ProjectInfo.Create(ProjectId.CreateNewId(), VersionStamp.Create(), "App", "App", LanguageNames.CSharp,
                compilationOptions: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary),
                parseOptions: new CSharpParseOptions(LanguageVersion.CSharp14),
                metadataReferences: Basic.Select(path => MetadataReference.CreateFromFile(path)), filePath: @"C:\app\App.csproj"));
            _document = _workspace.AddDocument(DocumentInfo.Create(DocumentId.CreateNewId(project.Id), "Service.cs",
                loader: TextLoader.From(TextAndVersion.Create(SourceText.From(Before), VersionStamp.Create())), filePath: @"C:\app\Service.cs")).Id;
            Committed = _workspace.CurrentSolution;
        }

        public FirstUse FirstUse { get; } = new();
        public Solution Committed { get; private set; }
        public Solution Last { get; private set; } = null!;

        public async Task<string?> SaveAsync(string text, bool accept = true)
        {
            var (solution, restart) = await FirstUse.GuardAsync(Committed.WithDocumentText(_document, SourceText.From(text)), Committed, CancellationToken.None);
            Last = solution;
            if (restart is null && accept)
            {
                Committed = solution;
                FirstUse.Accept(Committed);
            }
            return restart;
        }

        public bool Has(string member) => FirstUse.Has(Last.Projects.Single().GetCompilationAsync().Result!.GetTypeByMetadataName("Service")!.GetMembers(member).Single());

        public void Dispose() => _workspace.Dispose();
    }

    private static IEnumerable<string> Basic => ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
        .Where(p => Path.GetFileName(p) is "System.Private.CoreLib.dll" or "System.Runtime.dll" or "System.Collections.dll" or "System.Threading.dll" or
            "System.Runtime.CompilerServices.Unsafe.dll" or "System.Linq.Expressions.dll");

    /// <summary>An object of the saved code, as one that existed before <paramref name="member"/> was added (or a new one).</summary>
    private static (object Service, Type Type) Make(Solution solution, string member, bool existed = true) => Make(Load(solution), member, existed);

    private static Type Load(Solution solution)
    {
        var compilation = solution.Projects.Single().GetCompilationAsync().Result!;
        using var stream = new MemoryStream();
        var emit = compilation.Emit(stream);
        Assert.IsTrue(emit.Success, string.Join("\n", emit.Diagnostics) + "\n" + compilation.SyntaxTrees.First());
        return Assembly.Load(stream.ToArray()).GetType("Service")!;
    }

    private static (object Service, Type Type) Make(Type type, string member, bool existed = true)
    {
        var service = Activator.CreateInstance(type, nonPublic: true)!;
        if (existed)
        {
            const BindingFlags all = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
            type.GetField("WinAppHotReloadSet_" + member, all)!.SetValue(service, false);
            var field = type.GetField(member, all) ?? type.GetField($"<{member}>k__BackingField", all)!;
            field.SetValue(service, field.FieldType.IsValueType ? Activator.CreateInstance(field.FieldType) : null);
        }
        return (service, type);
    }

    private static object? Call(object service, Type type, string method, params object?[] args) => type.GetMethod(method)!.Invoke(service, args);

    [TestMethod]
    public async Task AnObjectThatExistedSetsTheFieldUpOnceWhenItFirstUsesIt()
    {
        using var session = new Session();
        Assert.IsNull(await session.SaveAsync("""
            class Service
            {
                private readonly System.Collections.Generic.List<int> _items = new();
                public int Count() { _items.Add(1); lock (_items) { } return int.Parse($"{this._items.Count}"); }
                public object Items() => _items;
            }
            """));

        var (existing, type) = Make(session.Committed, "_items");
        Assert.AreEqual(1, Call(existing, type, "Count"), "made on first use");
        Assert.AreEqual(2, Call(existing, type, "Count"), "and kept");

        var (made, _) = Make(type, "_items", existed: false);
        var fromConstructor = Call(made, type, "Items");
        Assert.AreEqual(1, Call(made, type, "Count"));
        Assert.AreSame(fromConstructor, Call(made, type, "Items"), "an object made after the save keeps what its constructor made");
    }

    [TestMethod]
    public async Task ValueTypesStringsNullsAndSettablePropertiesAreCovered()
    {
        using var session = new Session();
        Assert.IsNull(await session.SaveAsync("""
            class Service
            {
                public int MaxPoints { get; set; } = 60;
                private string? _name = "pulse";
                public string Path { get; set; } = string.Empty;
                public int Count() => MaxPoints;
                public string? Name() => _name;
                public void Rename(string? name) => _name = name;
            }
            """));

        var (existing, type) = Make(session.Committed, "MaxPoints");
        Assert.AreEqual(60, Call(existing, type, "Count"), "not 0");
        type.GetProperty("MaxPoints")!.SetValue(existing, 5);
        Assert.AreEqual(5, Call(existing, type, "Count"), "a write wins over the initializer");
        (existing, _) = Make(type, "Path");
        Assert.AreEqual("", type.GetProperty("Path")!.GetValue(existing), "string.Empty, not null");

        (existing, _) = Make(type, "_name");
        Assert.AreEqual("pulse", Call(existing, type, "Name"));
        (existing, _) = Make(type, "_name");
        Call(existing, type, "Rename", [null]);
        Assert.IsNull(Call(existing, type, "Name"), "null written before the first read stays null");
    }

    [TestMethod]
    public async Task ThreadsThatReadAtOnceGetTheSameValue()
    {
        using var session = new Session();
        Assert.IsNull(await session.SaveAsync("class Service { private readonly System.Collections.Generic.List<int> _items = new(); public object Items() => _items; }"));
        var (existing, type) = Make(session.Committed, "_items");

        var seen = new object?[64];
        Parallel.For(0, seen.Length, i => seen[i] = Call(existing, type, "Items"));

        Assert.AreEqual(1, seen.Distinct().Count());
    }

    [TestMethod]
    [DataRow("private int _count = 3; public void Add() => _count += 1;", DisplayName = "A compound assignment")]
    [DataRow("private System.Collections.Generic.List<int> _items = new(); public int Other(Service s) => s._items.Count;", DisplayName = "Another object's field")]
    [DataRow("private System.Collections.Generic.List<int> _items = new(); public object Tree() { System.Linq.Expressions.Expression<System.Func<int>> e = () => _items.Count; return e; }", DisplayName = "A read in an expression tree")]
    [DataRow("private int _count = 3; public void Bump() => System.Threading.Interlocked.Increment(ref _count);", DisplayName = "Passed by ref")]
    public async Task AUseThatCantBeGuardedRestarts(string members)
    {
        using var session = new Session();

        StringAssert.Contains(await session.SaveAsync($"class Service {{ {members} }}"), "is new, and objects that already exist don't have its value");
    }

    [TestMethod]
    public async Task TheDevelopersOwnErrorIsTheirsNotARestart()
    {
        using var session = new Session();

        Assert.IsNull(await session.SaveAsync("class Service { private readonly System.Collections.Generic.List<int> _items = new(); public int Count() => _items.Count + Missing; }", accept: false));
        Assert.IsTrue(session.Has("_items"));
    }

    [TestMethod]
    [DataRow("private readonly Helper _helper = new();", "_helper", DisplayName = "An app type: its constructor is app code")]
    [DataRow("private readonly System.Collections.Generic.List<int> _items = new(Size());", "_items", DisplayName = "Not made from constants")]
    [DataRow("[System.Obsolete] private readonly System.Collections.Generic.List<int> _items = new();", "_items", DisplayName = "An attribute (a source generator may read it)")]
    [DataRow("private int _count;", "_count", DisplayName = "No initializer: the default is right")]
    public async Task OutsideTheSafeSetIsNotTaken(string member, string name)
    {
        using var session = new Session();

        Assert.IsNull(await session.SaveAsync($"class Helper {{ }} class Service {{ {member} static int Size() => 1; }}"));
        Assert.IsFalse(session.Has(name));
    }

    [TestMethod]
    [DataRow("private System.Collections.Generic.List<int>? _items;", DisplayName = "Then without its initializer")]
    [DataRow("private string _items = \"s\";", DisplayName = "Then with another type")]
    public async Task ARefusedSaveLeavesNothingBehind(string next)
    {
        using var session = new Session();
        Assert.IsNotNull(await session.SaveAsync("class Service { private System.Collections.Generic.List<int> _items = new(); public void Add() => _items ??= new(); }"));

        await session.SaveAsync($"class Service {{ {next} public object? Items() => _items; }}");

        var taken = next.Contains("string");
        Assert.AreEqual(taken, session.Has("_items"), "only the new declaration counts");
        if (taken)
        {
            var (existing, type) = Make(session.Committed, "_items");
            Assert.AreEqual("s", Call(existing, type, "Items"));
        }
    }

    [TestMethod]
    [DataRow("private System.Collections.Generic.List<int>? _items;", null, DisplayName = "It loses its initializer: null, as in a clean build")]
    [DataRow("private System.Collections.Generic.List<int> _items = [7];", 7, DisplayName = "Another initializer before the first use: the new one")]
    public async Task AnAcceptedMemberFollowsItsDeclaration(string next, int? first)
    {
        using var session = new Session();
        Assert.IsNull(await session.SaveAsync("class Service { private System.Collections.Generic.List<int> _items = new(); public int? First() => _items?.Count > 0 ? _items[0] : null; }"));

        Assert.IsNull(await session.SaveAsync($"class Service {{ {next} public int? First() => _items?.Count > 0 ? _items[0] : null; }}"));

        var (existing, type) = Make(session.Committed, "_items");
        Assert.AreEqual(first, Call(existing, type, "First"));
    }

    [TestMethod]
    public async Task ARemovedMemberAddedAgainIsNewAgain()
    {
        using var session = new Session();
        const string with = "class Service { private System.Collections.Generic.List<int> _items = [1]; public int Count() => _items.Count; }";
        Assert.IsNull(await session.SaveAsync(with));
        Assert.IsNull(await session.SaveAsync(Before));
        Assert.IsFalse(session.Committed.Projects.Single().Documents.Single(d => d.Name == "Service.cs").GetTextAsync().Result.ToString().Contains("WinAppHotReloadSet_"));

        Assert.IsNull(await session.SaveAsync(with));

        var (existing, type) = Make(session.Committed, "_items");
        Assert.AreEqual(1, Call(existing, type, "Count"));
    }
}
