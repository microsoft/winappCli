// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace WinApp.HotReload.Tests;

[TestClass]
public sealed class KeptMembersTests
{
    private const string Pass1 = @"C:\app\obj\MainPage.i.g.cs";
    private const string Pass2 = @"C:\app\obj\MainPage.g.cs";
    private const string Code = @"C:\app\MainPage.xaml.cs";

    private static bool IsGenerated(string? path) => path?.EndsWith(".g.cs", StringComparison.Ordinal) == true;

    // What the XAML compiler writes for a page with x:Name="Title" and x:Name="Note", and a binding on element 7.
    private static string Page(bool title = true, bool obj7 = true) => $$"""
        namespace App
        {
            partial class MainPage
            {
                {{(title ? "[global::System.CodeDom.Compiler.GeneratedCode(\"x\", \"1\")] private global::System.Object Title;" : "")}}
                private global::System.Object Note;
                private partial class MainPage_obj1_Bindings
                {
                    {{(obj7 ? "private global::System.Object obj7; private static bool isobj7TextDisabled;" : "")}}
                    private global::System.Object obj5;
                }
                private class MainPage_obj1_BindingsTracking { {{(obj7 ? "private int tracked;" : "")}} }
            }
        }
        """;

    private static Compilation Compile(params (string Path, string Text)[] files) => CSharpCompilation.Create("App",
        files.Select(f => CSharpSyntaxTree.ParseText(f.Text, path: f.Path)), [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)],
        new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

    private static (string Path, string Text) UserCode(string body = "") => (Code, $"namespace App {{ partial class MainPage {{ private int _own; void Use() {{ {body} }} }} }}");

    /// <summary>The files as saved, with the texts <see cref="KeptMembers.Texts"/> gave in place of theirs.</summary>
    private static Compilation Saved(Dictionary<string, string> texts, params (string Path, string Text)[] files) =>
        Compile([.. files.Select(f => (f.Path, texts.GetValueOrDefault(f.Path) ?? f.Text))]);

    [TestMethod]
    public void TheFieldsTheMarkupRemovedGoBackInTheirClassInTheSameFile()
    {
        var before = Compile((Pass2, Page()), UserCode());
        var (texts, restart) = KeptMembers.Texts(before, Compile((Pass2, Page(title: false, obj7: false)), UserCode()), IsGenerated);
        Assert.IsNull(restart);
        CollectionAssert.AreEqual(new[] { Pass2 }, texts!.Keys.ToArray());

        var kept = Saved(texts, (Pass2, Page(title: false, obj7: false)), UserCode());
        Assert.AreEqual("", string.Join("\n", kept.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)));
        var page = kept.GetTypeByMetadataName("App.MainPage")!;
        var bindings = kept.GetTypeByMetadataName("App.MainPage+MainPage_obj1_Bindings")!;
        // In the same file: .NET hot reload sees an unchanged field, not a rename (ENC0020) or a deletion (ENC0033).
        Assert.AreEqual(Pass2, page.GetMembers("Title").Single().DeclaringSyntaxReferences.Single().SyntaxTree.FilePath);
        Assert.AreEqual(1, page.GetMembers("Title").Single().GetAttributes().Length, "its attributes are kept too");
        Assert.AreEqual(Accessibility.Private, page.GetMembers("Title").Single().DeclaredAccessibility);
        Assert.IsTrue(((IFieldSymbol)bindings.GetMembers("isobj7TextDisabled").Single()).IsStatic);
        Assert.IsFalse(bindings.GetMembers("obj7").IsEmpty);
        // A class that isn't partial gets its field back in its own declaration.
        Assert.IsFalse(kept.GetTypeByMetadataName("App.MainPage+MainPage_obj1_BindingsTracking")!.GetMembers("tracked").IsEmpty);
    }

    [TestMethod]
    public void AFieldTheMarkupDeclaresAgainIsNotKeptTwice()
    {
        var (texts, _) = KeptMembers.Texts(Compile((Pass2, Page()), UserCode()), Compile((Pass2, Page(title: false)), UserCode()), IsGenerated);
        // The running app now has Title from the kept line; the next save declares it in the markup again.
        var running = Saved(texts!, (Pass2, Page(title: false)), UserCode());
        var (again, restart) = KeptMembers.Texts(running, Compile((Pass2, Page()), UserCode()), IsGenerated);
        Assert.IsNull(restart);
        Assert.AreEqual(0, again!.Count);
    }

    [TestMethod]
    public void ARemovedNameTheAppsCodeStillUsesKeepsNothing()
    {
        // A build of the files as saved fails on Title: the save must be that error, not applied with a field kept for it.
        var (texts, restart) = KeptMembers.Texts(Compile((Pass2, Page()), UserCode("Title = null;")), Compile((Pass2, Page(title: false)), UserCode("Title = null;")), IsGenerated);
        Assert.IsNull(texts);
        Assert.IsNull(restart);
    }

    [TestMethod]
    public void WhatTheAppsOwnCodeRemovedIsLeftToHotReload()
    {
        // Removing _own from the code-behind is the developer's C# change: .NET hot reload decides it (a restart).
        var (texts, restart) = KeptMembers.Texts(Compile((Pass2, Page()), UserCode()), Compile((Pass2, Page()), (Code, "namespace App { partial class MainPage { void Use() { } } }")), IsGenerated);
        Assert.AreEqual(0, texts!.Count);
        Assert.IsNull(restart);
        // The earlier fork's compiler keeps its removed fields itself: nothing to keep.
        var fork = Compile((Pass1, "namespace App { partial class MainPage { private global::System.Object Title; } }"), UserCode());
        Assert.AreEqual(0, KeptMembers.Texts(fork, fork, IsGenerated).Texts!.Count);
    }

    // A DataTemplate's bindings class, named after the template's root element: wrapping that element renames it.
    private static string Template(string bindings) => $$"""
        namespace App
        {
            partial class MainPage
            {
                private static class Setters { public static void Set(object target, string value) { } }
                private partial class {{bindings}}
                {
                    private global::System.Object obj10;
                    private void Update(string value) => Setters.Set(obj10, value);
                }
            }
        }
        """;

    [TestMethod]
    public void AGeneratedClassTheMarkupNoLongerHasGoesBackWithItsOldCode()
    {
        var (texts, restart) = KeptMembers.Texts(Compile((Pass2, Template("MainPage_obj10_Bindings")), UserCode()), Compile((Pass2, Template("MainPage_obj18_Bindings")), UserCode()), IsGenerated);
        Assert.IsNull(restart);
        var kept = Saved(texts!, (Pass2, Template("MainPage_obj18_Bindings")), UserCode());
        Assert.AreEqual("", string.Join("\n", kept.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)));
        var old = kept.GetTypeByMetadataName("App.MainPage+MainPage_obj10_Bindings")!;
        Assert.IsFalse(old.GetMembers("Update").IsEmpty, "with its methods");
        Assert.AreEqual(Pass2, old.DeclaringSyntaxReferences.Single().SyntaxTree.FilePath);
    }

    [TestMethod]
    public void AClassWhoseOldCodeNoLongerCompilesGoesBackWithCodeThatDoesNothing()
    {
        // A removed element's tracking class calls an update method the markup no longer generates (a removed method
        // isn't kept: hot reload removes it).
        var after = Compile((Pass2, Template("MainPage_obj18_Bindings").Replace("public static void Set(object target, string value) { }", "")
            .Replace("Setters.Set(obj10, value)", "obj10 = value")), UserCode());
        var (texts, restart) = KeptMembers.Texts(Compile((Pass2, Template("MainPage_obj10_Bindings")), UserCode()), after, IsGenerated);
        Assert.IsNull(restart);
        var kept = Saved(texts!, (Pass2, Template("MainPage_obj18_Bindings").Replace("public static void Set(object target, string value) { }", "")
            .Replace("Setters.Set(obj10, value)", "obj10 = value")), UserCode());
        Assert.AreEqual("", string.Join("\n", kept.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)));
        var old = kept.GetTypeByMetadataName("App.MainPage+MainPage_obj10_Bindings")!;
        Assert.IsFalse(old.GetMembers("obj10").IsEmpty, "its fields stay");
        StringAssert.Matches(texts![Pass2], new System.Text.RegularExpressions.Regex(@"void Update\(string value\)\s*\{\s*\}"), "its code does nothing");
    }

    [TestMethod]
    public void AClassThatDoesntCompileEvenWithoutItsCodeRestarts()
    {
        // The old class has a field of a type the developer's own C# removed in the same save.
        string Before(bool helper) => Template("MainPage_obj10_Bindings").Replace("private global::System.Object obj10;", "private global::System.Object obj10; private App.Helper helper;")
            + (helper ? "namespace App { class Helper { } }" : "");
        var (texts, restart) = KeptMembers.Texts(Compile((Pass2, Before(helper: true)), UserCode()), Compile((Pass2, Template("MainPage_obj18_Bindings")), UserCode()), IsGenerated);
        Assert.IsNull(texts);
        StringAssert.StartsWith(restart, "this change removes MainPage_obj10_Bindings");
    }
}
