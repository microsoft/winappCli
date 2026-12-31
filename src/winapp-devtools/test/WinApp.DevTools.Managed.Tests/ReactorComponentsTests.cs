// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace WinApp.DevTools.Managed.Tests;

[TestClass]
public sealed class ReactorComponentsTests
{
    public enum Filter { All, Active, Done }

    public sealed record TaskItem(int Id, string Title);

    private sealed class Counter
    {
        public object Render() => (Action)Increment;
        public static void Increment() { }
        public Action Lambda() => () => Increment();
        public Action Local()
        {
            return Step;
            static void Step() { }
        }
    }

    [TestMethod]
    public void Pdb_LocatesALambdaAtItsLine()
    {
        var span = ReactorPdb.Locate(new Counter().Lambda().Method);
        Assert.IsNotNull(span);
        var line = File.ReadAllLines(span.File)[span.Line - 1];
        Assert.Contains("public Action Lambda()", line);
    }

    [TestMethod]
    public void Open_LeavesThePdbFreeForTheNextBuild()
    {
        var built = typeof(ReactorComponentsTests).Assembly.Location;
        var folder = Directory.CreateTempSubdirectory("winapp-pdb-").FullName;
        try
        {
            var assembly = Path.Combine(folder, Path.GetFileName(built));
            var pdb = Path.ChangeExtension(assembly, ".pdb");
            File.Copy(built, assembly);
            File.Copy(Path.ChangeExtension(built, ".pdb"), pdb);
            using (var beside = ReactorPdb.Open(assembly))
            {
                Assert.IsNotNull(beside);
                File.WriteAllText(pdb, "rebuilt");
                Assert.AreNotEqual(0, beside.GetMetadataReader().Documents.Count, "it still answers for the running build");
            }

            // As in a packaged app, only the path the build recorded leads to the PDB now.
            File.Delete(pdb);
            using var recorded = ReactorPdb.Open(assembly);
            Assert.IsNotNull(recorded);
            using var stream = File.OpenRead(assembly);
            using var pe = new System.Reflection.PortableExecutable.PEReader(stream);
            var entry = pe.ReadDebugDirectory().First(item => item.Type == System.Reflection.PortableExecutable.DebugDirectoryEntryType.CodeView);
            using var writer = new FileStream(pe.ReadCodeViewDebugDirectoryData(entry).Path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // What Reactor's source generator emits for each call site. The data is a real one, for a Badge.cs.
    [AttributeUsage(AttributeTargets.Method, AllowMultiple = true)]
    private sealed class FakeInterceptsLocationAttribute(int version, string data) : Attribute
    {
        public int Version => version;
        public string Data => data;
    }

    private static class ReactorSourceMapInterceptors
    {
        [FakeInterceptsLocation(1, "RqOchPUSJeSMfh4xP7M0t7YAAABCYWRnZS5jcw==")]
        public static void Badge() { }

        [FakeInterceptsLocation(2, "RqOchPUSJeSMfh4xP7M0t7YAAABPdGhlci5jcw==")]
        [FakeInterceptsLocation(1, "not base64")]
        [FakeInterceptsLocation(1, "AAAA")]
        public static void Unreadable() { }

        [FakeInterceptsLocation(1, "RqOchPUSJeSMfh4xP7M0t7YAAABUd2ljZS5jcw==")]
#line 1 "Home/Twice.cs"
        public static void Twice() { }
#line 1 "Settings/Twice.cs"
        public static void AlsoTwice() { }
#line default
    }

    private static class ReactorWrapperSourceMapInterceptors
    {
        [FakeInterceptsLocation(1, "RqOchPUSJeSMfh4xP7M0t7YAAABXcmFwcGVkLmNz")]
        public static void Wrapped() { }
    }

    [TestMethod]
    public void CompiledHashes_ComeFromTheInterceptorsOfTheFile()
    {
        var module = typeof(ReactorSourceMapInterceptors).Module;
        ReactorPdb.ClearCompiledHashes();
        var hashes = ReactorPdb.CompiledHashes(module, "badge.cs");
        Assert.AreEqual("46A39C84F51225E48C7E1E313FB334B7", hashes.Single());
        Assert.HasCount(1, ReactorPdb.CompiledHashes(module, "Wrapped.cs"), "a file may call only generated wrappers");
        Assert.IsEmpty(ReactorPdb.CompiledHashes(module, "Twice.cs"), "the hash may be the other Twice.cs's");
        Assert.IsEmpty(ReactorPdb.CompiledHashes(module, "Other.cs"), "an unknown version is not guessed at");
        Assert.IsEmpty(ReactorPdb.CompiledHashes(typeof(string).Module, "Badge.cs"), "nor is a module without interceptors");

        Assert.AreSame(hashes, ReactorPdb.CompiledHashes(module, "Badge.cs"), "they are read once");
        ReactorEvents.ClearCache(null);
        Assert.AreNotSame(hashes, ReactorPdb.CompiledHashes(module, "Badge.cs"), "until Hot Reload applies an edit");
    }

    [TestMethod]
    public void CallSiteHashes_ComeFromWhicheverAssemblyHasTheFile()
    {
        var assemblies = new[] { typeof(string).Assembly, typeof(ReactorSourceMapInterceptors).Assembly };
        Assert.AreEqual("46A39C84F51225E48C7E1E313FB334B7", ReactorPdb.CallSiteHashes(assemblies, "badge.cs").Single());
        Assert.HasCount(1, ReactorPdb.CallSiteHashes(assemblies, "Twice.cs"), "a file with a call site is one of those named so");
        Assert.IsEmpty(ReactorPdb.CallSiteHashes(assemblies, "Missing.cs"));

        // The agent stands in for Reactor here: this assembly references it, as an app references Reactor.
        var api = ReactorApi.ForAssembly(typeof(ReactorPdb).Assembly);
        Assert.AreEqual("{\"state\":\"ok\",\"compiled\":[\"46A39C84F51225E48C7E1E313FB334B7\"]}",
            ReactorProvider.DescribeCompiled(api, assemblies, @"C:\src\Badge.cs"), "the engine reads this answer");
        Assert.IsFalse(api.IsUsedBy(typeof(string).Assembly), "only assemblies that use Reactor are read");
    }

    [TestMethod]
    public void TryParse_ConvertsToTheHookTypeOrExplainsWhyNot()
    {
        Assert.IsTrue(ReactorComponents.TryParse("42", typeof(int), out var number, out _));
        Assert.AreEqual(42, number);
        Assert.IsTrue(ReactorComponents.TryParse("done", typeof(Filter), out var filter, out _));
        Assert.AreEqual(Filter.Done, filter);
        Assert.IsTrue(ReactorComponents.TryParse("null", typeof(int?), out var none, out _));
        Assert.IsNull(none);
        Assert.IsTrue(ReactorComponents.TryParse("1.5", typeof(double), out var real, out _));
        Assert.AreEqual(1.5, real);

        Assert.IsFalse(ReactorComponents.TryParse("maybe", typeof(bool), out _, out var error));
        Assert.Contains("true or false", error!);
        Assert.IsFalse(ReactorComponents.TryParse("Later", typeof(Filter), out _, out error));
        Assert.Contains("All, Active, Done", error!);
        Assert.IsFalse(ReactorComponents.TryParse("x", typeof(int), out _, out error));
        Assert.Contains("not a valid int", error!);
        Assert.IsFalse(ReactorComponents.TryParse("{}", typeof(TaskItem), out _, out error));
        Assert.Contains("cannot be typed as text", error!);
        Assert.IsFalse(ReactorComponents.TryParse("null", typeof(int), out _, out _));
    }

    [TestMethod]
    public void TryParse_IsStrictAboutNumbersAndEnums()
    {
        Assert.IsFalse(ReactorComponents.TryParse("3,5", typeof(double), out _, out var error), "a group separator is not a decimal point");
        Assert.Contains("not a valid double", error!);
        Assert.IsFalse(ReactorComponents.TryParse("2,5", typeof(decimal), out _, out _));
        Assert.IsFalse(ReactorComponents.TryParse("1,000", typeof(int), out _, out _));
        Assert.IsFalse(ReactorComponents.TryParse("3.4e39", typeof(float), out _, out _), "out of range is not Infinity");
        Assert.IsFalse(ReactorComponents.TryParse("1e999", typeof(double), out _, out _));
        Assert.IsFalse(ReactorComponents.TryParse("300", typeof(byte), out _, out _));
        Assert.IsTrue(ReactorComponents.TryParse("-1.5e3", typeof(double), out var real, out _));
        Assert.AreEqual(-1500.0, real);
        Assert.IsTrue(ReactorComponents.TryParse("2.5", typeof(decimal), out var money, out _));
        Assert.AreEqual(2.5m, money);

        Assert.IsFalse(ReactorComponents.TryParse("All,Done", typeof(Filter), out _, out error), "a plain enum holds one member");
        Assert.Contains("All, Active, Done", error!);
        Assert.IsTrue(ReactorComponents.TryParse("Read,Write", typeof(Access), out var access, out _));
        Assert.AreEqual(Access.Read | Access.Write, access);
    }

    [Flags]
    private enum Access { None = 0, Read = 1, Write = 2 }

    [TestMethod]
    public void FriendlyTypeName_ReadsAsCSharp()
    {
        Assert.AreEqual("string?", ReactorComponents.FriendlyTypeName(typeof(string)) + "?");
        Assert.AreEqual("int?", ReactorComponents.FriendlyTypeName(typeof(int?)));
        Assert.AreEqual("Dictionary<string, int>", ReactorComponents.FriendlyTypeName(typeof(Dictionary<string, int>)));
    }

    [TestMethod]
    public void HandlerName_DemanglesLambdasLocalFunctionsAndMethodGroups()
    {
        Assert.AreEqual("Counter.Increment", ReactorComponents.HandlerName((Action)Counter.Increment));
        Assert.AreEqual("lambda in Counter.Lambda", ReactorComponents.HandlerName(new Counter().Lambda()));
        Assert.AreEqual("Step in Counter.Local", ReactorComponents.HandlerName(new Counter().Local()));
    }

    private sealed record ButtonElement(string Label)
    {
        public Action? OnClick { get; init; }
        public Action<string>? OnRename { get; init; }
        public Action<TaskItem>? OnDrop { get; init; }
        public ButtonModifiers? Modifiers { get; init; }
    }

    private sealed record ButtonModifiers
    {
        public Action<int>? OnPointerWheel { get; init; }
    }

    [TestMethod]
    public void Handlers_ListsRecordAndModifierHandlersAndSynthesizesOnlyHonestArguments()
    {
        var clicks = 0;
        string? renamed = null;
        var tag = new ButtonElement("Save")
        {
            OnClick = () => clicks++,
            OnRename = text => renamed = text,
            OnDrop = _ => { },
            Modifiers = new ButtonModifiers { OnPointerWheel = _ => { } },
        };

        var handlers = ReactorHandlers.Read(tag);
        Assert.AreSequenceEqual(new[] { "OnClick", "OnRename", "OnDrop", "OnPointerWheel" }, handlers.Select(h => h.Event).ToArray(), SequenceOrder.InAnyOrder);
        Assert.IsTrue(handlers.Single(h => h.Event == "OnPointerWheel").Modifier);
        Assert.AreSame(handlers[0], ReactorHandlers.Find(handlers, "click"));

        Assert.IsTrue(ReactorHandlers.TryArguments(tag.OnClick, null, "", out var args, out _));
        tag.OnClick.DynamicInvoke(args);
        Assert.AreEqual(1, clicks);

        Assert.IsFalse(ReactorHandlers.TryArguments(tag.OnRename, null, "", out _, out var why));
        Assert.Contains("--value", why!);
        Assert.IsTrue(ReactorHandlers.TryArguments(tag.OnRename, null, "Draft", out args, out _));
        tag.OnRename.DynamicInvoke(args);
        Assert.AreEqual("Draft", renamed);

        Assert.IsFalse(ReactorHandlers.TryArguments(tag.OnDrop, null, "", out _, out why));
        Assert.Contains("cannot create a TaskItem", why!);
        Assert.IsFalse(ReactorHandlers.TryArguments(tag.OnClick, null, "extra", out _, out why));
        Assert.AreEqual("(string obj)", ReactorHandlers.Signature(tag.OnRename));
    }

    [TestMethod]
    public void Resources_ParseColorsByHex()
    {
        Assert.IsTrue(ResourceOps.TryColor("#FF0067C0", out var color));
        Assert.AreEqual((byte)0x67, color.G);
        Assert.IsTrue(ResourceOps.TryColor("#C42B1C", out color));
        Assert.AreEqual((byte)0xFF, color.A);
        Assert.IsFalse(ResourceOps.TryColor("#12", out _));
    }

    [TestMethod]
    public void Resources_RevertedWhenTheLiveValueIsNotTheOneWritten()
    {
        Assert.IsTrue(ResourceOps.Reverted("elem value 2", "scoped plain", found: true), "the app wrote the key again");
        Assert.IsTrue(ResourceOps.Reverted("elem value 2", null, found: false), "the app removed the key");
        Assert.IsFalse(ResourceOps.Reverted("elem value 2", "elem value 2", found: true));
        var written = new object();
        Assert.IsFalse(ResourceOps.Reverted(written, written, found: true));
    }

    [TestMethod]
    public void Resources_ReadOnlyAppResourcesNamesTheNextStep()
    {
        Assert.Contains("--scope element", ResourceOps.ReadOnlyAppResources);
        Assert.Contains("MergedDictionaries", ResourceOps.ReadOnlyAppResources);
        Assert.IsFalse(ResourceOps.ReadOnlyAppResources.Contains("COMException", StringComparison.Ordinal));
    }

    [TestMethod]
    public void ErrorScreen_RecognizesReactorsBuiltInHeadlinesAndSaysWhatToDo()
    {
        Assert.IsTrue(ReactorApi.IsErrorScreenHeadline("Render error: ArgumentException: ShowAttached failed."));
        Assert.IsTrue(ReactorApi.IsErrorScreenHeadline("Something went wrong."));
        Assert.IsFalse(ReactorApi.IsErrorScreenHeadline("⚠ Render error: in-tree placeholder"), "a component's in-tree placeholder is not the host's screen");
        Assert.IsFalse(ReactorApi.IsErrorScreenHeadline("Render errors: 2"));
        Assert.IsFalse(ReactorApi.IsErrorScreenHeadline(null));

        var reason = ReactorApi.ErrorScreenReason("MainShell", "Render error: ArgumentException: ShowAttached failed.");
        Assert.StartsWith("this window shows Reactor's error screen instead of <MainShell>", reason);
        Assert.Contains("Render error: ArgumentException: ShowAttached failed. Fix the error", reason);
        Assert.Contains("instead of its root component", ReactorApi.ErrorScreenReason(null, "Something went wrong."));
    }
}
