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
        var project = Directory.CreateDirectory(Path.Combine(_root, "App")).FullName;
        var obj = Directory.CreateDirectory(Path.Combine(project, "obj")).FullName;
        Directory.CreateDirectory(Path.Combine(obj, "XamlHotReload"));
        File.WriteAllText(Path.Combine(obj, "XamlHotReload", "typeinfo.txt"), "");
        File.WriteAllText(Path.Combine(obj, "XamlHotReload", "build.txt"), "1");
        var inputs = Path.Combine(obj, "input.json");
        File.WriteAllText(inputs, """{ "CompileMode": "RealBuildPass2", "XamlPages": [ { "ItemSpec": "MainPage.xaml" } ] }""");
        var page = Path.Combine(project, "MainPage.xaml");
        File.WriteAllText(page, """<Page x:Class="App.MainPage" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" />""");

        var tools = Directory.CreateDirectory(Path.Combine(_root, "winui", "tools", "net472")).FullName;
        var exe = Path.Combine(tools, "XamlCompiler.exe");
        var mscorlib = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Microsoft.NET", "Framework64", "v4.0.30319", "mscorlib.dll");
        var emitted = CSharpCompilation.Create("XamlCompiler", [CSharpSyntaxTree.ParseText(Fake)], [MetadataReference.CreateFromFile(mscorlib)],
            new CSharpCompilationOptions(OutputKind.ConsoleApplication)).Emit(exe);
        Assert.IsTrue(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));
        File.WriteAllText(Path.Combine(tools, "modes.txt"), modes);
        File.WriteAllText(Path.Combine(tools, "answer.txt"),
            """{"Id":{ID},"Success":true,"Xbf":{""" + JsonSerializer.Serialize(Path.Combine(obj, "MainPage.xbf")) + """:"AA=="}}""");

        string[] arguments = [$"/reference:{Path.Combine(_root, "winui", "lib", "Microsoft.WinUI.dll")}", Path.Combine(obj, "XamlTypeInfo.g.cs")];
        using var compiler = XamlCompiler.Start(arguments, project, inputs, Path.Combine(obj, "none.txt"), out var unavailable);
        Assert.IsNotNull(compiler, unavailable);
        var first = await compiler.CompileAsync([page], Task.FromResult<byte[]?>(null), (_, _) => false, CancellationToken.None);
        if (modes == "answer" && memoryLimit == 0)
        {
            // A crash between saves.
            Assert.IsNull(first.Error);
            Assert.AreEqual(0, compiler.TakeHealthNotes().Count);
            foreach (var running in Process.GetProcessesByName("XamlCompiler").Where(p => string.Equals(p.MainModule?.FileName, exe, StringComparison.OrdinalIgnoreCase)))
            {
                running.Kill();
                running.WaitForExit();
            }
            first = await compiler.CompileAsync([page], Task.FromResult<byte[]?>(null), (_, _) => false, CancellationToken.None);
        }

        Assert.AreEqual(error, first.Error is { } e ? e[(e.IndexOf("the XAML", StringComparison.Ordinal))..e.IndexOf("; save again", StringComparison.Ordinal)] : null);
        StringAssert.Contains(string.Join("\n", compiler.TakeHealthNotes()), note);
        if (error is null)
        {
            Assert.AreEqual(1, first.Markup.Count);
            var next = await compiler.CompileAsync([page], Task.FromResult<byte[]?>(null), (_, _) => false, CancellationToken.None);
            Assert.IsNull(next.Error, "the next save works too");
        }
    }
}
