// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics;
using System.Text.Json;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace WinApp.HotReload.Tests;

/// <summary>
/// The XAML compiler service's health check, against a fake XamlCompiler.exe (a .NET Framework program, as the real one
/// is). Each time it starts, it takes the next line of modes.txt: answer, exit, hang, or garbage (a line that isn't JSON first).
/// </summary>
[TestClass]
public sealed class XamlServiceHealthTests
{
    private const string Fake = """
        using System;
        using System.IO;
        using System.Threading;

        static class Program
        {
            static int Main()
            {
                var dir = AppDomain.CurrentDomain.BaseDirectory;
                var starts = Path.Combine(dir, "starts.txt");
                var n = File.Exists(starts) ? int.Parse(File.ReadAllText(starts)) : 0;
                File.WriteAllText(starts, (n + 1).ToString());
                var modes = File.ReadAllLines(Path.Combine(dir, "modes.txt"));
                var mode = modes[Math.Min(n, modes.Length - 1)];
                var answer = File.ReadAllText(Path.Combine(dir, "answer.txt"));
                string line;
                while ((line = Console.ReadLine()) != null && line.Length > 0)
                {
                    File.AppendAllText(Path.Combine(dir, "requests.txt"), line + "\n");
                    if (mode == "exit") return 3;
                    if (mode == "hang") Thread.Sleep(Timeout.Infinite);
                    if (mode == "garbage") Console.WriteLine("{not json");
                    var start = line.IndexOf("\"Id\":") + 5;
                    Console.WriteLine(answer.Replace("{ID}", line.Substring(start, line.IndexOf(',', start) - start)));
                }
                return 0;
            }
        }
        """;

    private string _root = null!;

    [TestInitialize]
    public void Setup() => _root = Directory.CreateTempSubdirectory("xaml-health-").FullName;

    [TestCleanup]
    public void Cleanup()
    {
        XamlCompiler.AnswerTimeout = TimeSpan.FromSeconds(120);
        XamlCompiler.MemoryLimit = 2L << 30;
        try
        {
            Directory.Delete(_root, true);
        }
        catch (IOException)
        {
        }
    }

    [TestMethod]
    [DataRow("answer", 0L, "save", "stopped (exit code", null, DisplayName = "Stopped between saves: started again, the save applies")]
    [DataRow("answer", 0L, "stop", "stopped (exit code", null, DisplayName = "Stopped before winapp stops it (new references): reported, the save applies")]
    [DataRow("hang\nanswer", 0L, "", "didn't answer in 2 s", null, DisplayName = "Hung: started again after the timeout, the save applies")]
    [DataRow("garbage\nanswer", 0L, "", "gave an answer winapp can't read", null, DisplayName = "Wrong output: started again, the save applies")]
    [DataRow("answer", 1L, "", "MB of memory", null, DisplayName = "Over the memory limit: started again, the save applies")]
    [DataRow("exit", 0L, "", "stopped (exit code 3)", "the XAML compiler failed (the service stopped (exit code 3) twice)", DisplayName = "Stops every time: an error, not a hang or a crash")]
    public async Task AnUnhealthyServiceStartsAgainWithANote(string modes, long memoryLimit, string crash, string note, string? error)
    {
        XamlCompiler.AnswerTimeout = TimeSpan.FromSeconds(2);
        if (memoryLimit > 0)
        {
            XamlCompiler.MemoryLimit = memoryLimit;
        }
        using var compiler = StartFake(modes, [], out var page, out var tools);
        var first = await compiler.CompileAsync([page], Task.FromResult<byte[]?>(null), (_, _) => false, CancellationToken.None);
        if (crash.Length > 0)
        {
            // A crash between saves, found by the next save or by winapp stopping the service (new references).
            Assert.IsNull(first.Error);
            Assert.AreEqual(0, compiler.TakeHealthNotes().Count);
            foreach (var running in Process.GetProcessesByName("XamlCompiler").Where(p => string.Equals(p.MainModule?.FileName, Path.Combine(tools, "XamlCompiler.exe"), StringComparison.OrdinalIgnoreCase)))
            {
                running.Kill();
                running.WaitForExit();
            }
            if (crash == "stop")
            {
                compiler.Stop();
                StringAssert.Contains(string.Join("\n", compiler.TakeHealthNotes()), note);
            }
            first = await compiler.CompileAsync([page], Task.FromResult<byte[]?>(null), (_, _) => false, CancellationToken.None);
        }

        Assert.AreEqual(error, first.Error is { } e ? e[(e.IndexOf("the XAML", StringComparison.Ordinal))..e.IndexOf("; save again", StringComparison.Ordinal)] : null);
        if (crash != "stop")
        {
            StringAssert.Contains(string.Join("\n", compiler.TakeHealthNotes()), note);
        }
        if (error is null)
        {
            Assert.AreEqual(1, first.Markup.Count);
            var next = await compiler.CompileAsync([page], Task.FromResult<byte[]?>(null), (_, _) => false, CancellationToken.None);
            Assert.IsNull(next.Error, "the next save works too");
        }
    }

    [TestMethod]
    public async Task AProjectFileSaveKeepsTheLibraryImagesSoTheServiceStartsOnce()
    {
        // A class library (Lib) whose code changed: the service loads its image in place of the built assembly.
        var library = Path.Combine(_root, "Lib", "obj", "ref", "Lib.dll");
        var image = new MemoryStream();
        Assert.IsTrue(CSharpCompilation.Create("Lib", [CSharpSyntaxTree.ParseText("public class Chip { }")],
            [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)], new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)).Emit(image).Success);
        using var compiler = StartFake("answer", [library], out var page, out var tools);
        int Starts() => int.Parse(File.ReadAllText(Path.Combine(tools, "starts.txt")));
        async Task SaveAsync() => Assert.IsNull((await compiler.CompileAsync([page], Task.FromResult<byte[]?>(null), (_, _) => false, CancellationToken.None)).Error);

        await SaveAsync();
        compiler.UseLibraryImages([image.ToArray()]);
        await SaveAsync();
        Assert.AreEqual(2, Starts());

        // A project file save (a new reference): the service starts again with the references, and the image.
        compiler.UseReferences([library, Path.Combine(_root, "Other.dll")]);
        await SaveAsync();
        compiler.UseLibraryImages([image.ToArray()]);
        await SaveAsync();
        Assert.AreEqual(3, Starts(), "the next save started the service a second time for an image it already had");
        StringAssert.Contains(File.ReadAllText(Path.Combine(compiler.Intermediate, "input.hotreload.json")), "WinAppHotReloadImages");
    }

    [TestMethod]
    public async Task TheServiceHearsWhetherTheAppTookTheCompile()
    {
        using var compiler = StartFake("answer", [], out var page, out var tools);
        string[] Requests() => [.. File.ReadAllLines(Path.Combine(tools, "requests.txt")).Select(l => l.Contains("\"Accept\":true") ? "accept" : l.Contains("\"Discard\":true") ? "discard" : "compile")];

        await compiler.CompileAsync([page], Task.FromResult<byte[]?>(null), (_, _) => false, CancellationToken.None);
        compiler.Applied();
        // A save the app didn't take (a C# error, markup the app rejected), then the next save.
        await compiler.CompileAsync([page], Task.FromResult<byte[]?>(null), (_, _) => false, CancellationToken.None);
        await compiler.CompileAsync([page], Task.FromResult<byte[]?>(null), (_, _) => false, CancellationToken.None);

        string[] compiles = ["compile", "compile"];
        // The warm-up's output never reaches the app, so the service forgets it (else it never returns that
        // XamlTypeInfo again: a type from a reference just added stays unknown to the app).
        CollectionAssert.AreEqual((string[])[.. compiles, "discard", .. compiles, "accept", .. compiles, "discard", .. compiles], Requests(), string.Join(", ", Requests()));
    }

    [TestMethod]
    public async Task AServiceStartedAgainDuringASaveHearsThatTheAppTookIt()
    {
        using var compiler = StartFake("answer", [], out var page, out var tools);
        await compiler.CompileAsync([page], Task.FromResult<byte[]?>(null), (_, _) => false, CancellationToken.None);
        compiler.Applied();
        foreach (var running in Process.GetProcessesByName("XamlCompiler").Where(p => string.Equals(p.MainModule?.FileName, Path.Combine(tools, "XamlCompiler.exe"), StringComparison.OrdinalIgnoreCase)))
        {
            running.Kill();
            running.WaitForExit();
        }

        // The save finds the service stopped, and compiles on a new one: that one keeps what the app took.
        Assert.IsNull((await compiler.CompileAsync([page], Task.FromResult<byte[]?>(null), (_, _) => false, CancellationToken.None)).Error);
        compiler.Applied();

        StringAssert.EndsWith(File.ReadAllLines(Path.Combine(tools, "requests.txt"))[^1], "\"Accept\":true}");
    }

    /// <summary>A compiler on the fake service, for an app with one page and these reference assemblies.</summary>
    private XamlCompiler StartFake(string modes, string[] references, out string page, out string tools)
    {
        var project = Directory.CreateDirectory(Path.Combine(_root, "App")).FullName;
        var obj = Directory.CreateDirectory(Path.Combine(project, "obj")).FullName;
        Directory.CreateDirectory(Path.Combine(obj, "XamlCompileHistory"));
        File.WriteAllText(Path.Combine(obj, "XamlCompileHistory", "typeinfo.txt"), "");
        File.WriteAllText(Path.Combine(obj, "XamlCompileHistory", "build.txt"), "1");
        var inputs = Path.Combine(obj, "input.json");
        File.WriteAllText(inputs, $$"""
            { "CompileMode": "RealBuildPass2", "XamlPages": [ { "ItemSpec": "MainPage.xaml" } ],
              "ReferenceAssemblies": [ {{string.Join(", ", references.Select(r => $$"""{ "ItemSpec": {{JsonSerializer.Serialize(r)}}, "FullPath": {{JsonSerializer.Serialize(r)}} }"""))}} ] }
            """);
        page = Path.Combine(project, "MainPage.xaml");
        File.WriteAllText(page, """<Page x:Class="App.MainPage" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" />""");

        tools = Directory.CreateDirectory(Path.Combine(_root, "winui", "tools", "net472")).FullName;
        var mscorlib = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Microsoft.NET", "Framework64", "v4.0.30319", "mscorlib.dll");
        var emitted = CSharpCompilation.Create("XamlCompiler", [CSharpSyntaxTree.ParseText(Fake)], [MetadataReference.CreateFromFile(mscorlib)],
            new CSharpCompilationOptions(OutputKind.ConsoleApplication)).Emit(Path.Combine(tools, "XamlCompiler.exe"));
        Assert.IsTrue(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));
        File.WriteAllText(Path.Combine(tools, "modes.txt"), modes);
        File.WriteAllText(Path.Combine(tools, "answer.txt"),
            """{"Id":{ID},"Success":true,"Xbf":{""" + JsonSerializer.Serialize(Path.Combine(obj, "MainPage.xbf")) + """:"AA=="}}""");

        string[] arguments = [$"/reference:{Path.Combine(_root, "winui", "lib", "Microsoft.WinUI.dll")}", Path.Combine(obj, "XamlTypeInfo.g.cs")];
        var compiler = XamlCompiler.Start(arguments, project, inputs, Path.Combine(obj, "none.txt"), out var unavailable);
        Assert.IsNotNull(compiler, unavailable);
        return compiler;
    }
}