// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace WinApp.HotReload.Tests;

[TestClass]
public sealed class SavedTextTests
{
    private static string Generated(string checksum, string fallback, int methods = 40) =>
        $"#pragma checksum \"C:\\app\\MainPage.xaml\" \"{{8829d00f-11b8-4213-878b-770e8597ac16}}\" \"{checksum}\"\r\n" +
        "namespace App\r\n{\r\n    partial class MainPage\r\n    {\r\n" +
        string.Concat(Enumerable.Range(0, methods).Select(i => $"        private void Update_{i}(string value)\r\n        {{\r\n            Set(value ?? \"{(i == methods - 5 ? fallback : "x" + i)}\");\r\n        }}\r\n")) +
        "        private void Set(string value) { }\r\n    }\r\n}\r\n";

    [TestMethod]
    public void TheEditGivesExactlyTheSavedText()
    {
        var random = new Random(7);
        var lines = Generated("00", "(none)").Split('\n').ToList();
        var text = string.Join('\n', lines);
        var old = SavedText.From(text);
        for (var round = 0; round < 200; round++)
        {
            for (var e = random.Next(1, 6); e > 0; e--)
            {
                var at = random.Next(lines.Count);
                switch (random.Next(3))
                {
                    case 0: lines.Insert(at, $"        // added {round}.{e}\r"); break;
                    case 1: if (lines.Count > 1) { lines.RemoveAt(at); } break;
                    default: lines[at] = lines[at].TrimEnd('\r') + $" /* {round} */\r"; break;
                }
            }
            text = string.Join('\n', lines);
            var steps = SavedText.Steps(old, text);
            Assert.AreEqual(text, steps[^1].ToString(), $"round {round}");
            old = steps[^1];
        }
        // A text that shares no line goes in one change.
        var other = string.Concat(Enumerable.Range(0, 600).Select(i => $"line {i}\n"));
        Assert.AreEqual(other, SavedText.Steps(old, other)[^1].ToString());
        Assert.AreEqual("", SavedText.Steps(SavedText.From(other), "")[^1].ToString());
        Assert.AreEqual(0, SavedText.Steps(old, old.ToString()).Count);
    }

    [TestMethod]
    public async Task ASaveReparsesOnlyTheLinesThatChanged()
    {
        // A XAML save changes the generated code's checksum on line 1 and one value deep in the file.
        using var workspace = new AdhocWorkspace();
        var project = workspace.AddProject("App", LanguageNames.CSharp);
        var document = workspace.AddDocument(project.Id, "MainPage.g.cs", SavedText.From(Generated("00", "(none)")));
        var before = (await document.GetSyntaxRootAsync())!;
        var saved = Generated("11", "(none 1)");

        var solution = await SavedText.ApplyAsync(document.Project.Solution, document.Id, saved, CancellationToken.None);
        var incremental = (await solution.GetDocument(document.Id)!.GetSyntaxRootAsync())!;
        var reparsed = (await document.WithText(SavedText.From(saved)).GetSyntaxRootAsync())!;

        Assert.AreEqual(saved, incremental.ToFullString());
        static MethodDeclarationSyntax Method(SyntaxNode root, int i) => root.DescendantNodes().OfType<MethodDeclarationSyntax>().ElementAt(i);
        Assert.IsTrue(Method(incremental, 10).IsIncrementallyIdenticalTo(Method(before, 10)), "an unchanged method is shared with the old tree");
        Assert.IsFalse(Method(incremental, 35).IsIncrementallyIdenticalTo(Method(before, 35)), "the changed method is parsed again");
        Assert.IsFalse(Method(reparsed, 10).IsIncrementallyIdenticalTo(Method(before, 10)), "a new text parses everything again");
    }

    [TestMethod]
    public void AnOldTextOfAnotherKindIsReplacedWhole()
    {
        // The build's file, read with another encoding or checksum: the save's text has the save's encoding and checksum.
        var built = SourceText.From("class A { }\n", new UTF8Encoding(false), SourceHashAlgorithm.Sha1);
        var saved = SavedText.Steps(built, "class A { int x; }\n").Single();
        Assert.AreEqual(SourceHashAlgorithm.Sha256, saved.ChecksumAlgorithm);
        Assert.AreEqual(Encoding.UTF8, saved.Encoding);
        Assert.AreEqual(SourceHashAlgorithm.Sha256, SavedText.Steps(saved, "class A { int y; }\n").Single().ChecksumAlgorithm);
    }
}
