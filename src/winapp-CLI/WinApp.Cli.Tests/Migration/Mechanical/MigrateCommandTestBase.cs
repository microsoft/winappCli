// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.CommandLine;
using System.Text.Json;

namespace UwpMigration.Mechanical.Tests;

[DoNotParallelize]
public abstract class MigrateCommandTestBase : BaseCommandTests
{
    private static readonly SemaphoreSlim ConsoleGate = new(1, 1);

    private protected FakeProcessRunner FakeDotNet { get; } = new();

    private protected async Task<(int ExitCode, string Output)>
        InvokeCapturingConsoleAsync(
            Command command,
            params string[] args)
    {
        await ConsoleGate.WaitAsync(TestContext.CancellationToken);
        var original = Console.Out;
        using var writer = new StringWriter();
        try
        {
            Console.SetOut(writer);
            var exit = await ParseAndInvokeAsync(
                command,
                args,
                TestContext.CancellationToken);
            return (exit, writer.ToString());
        }
        finally
        {
            Console.SetOut(original);
            ConsoleGate.Release();
        }
    }

    private protected DirectoryInfo NewTarget(string name) =>
        new(Path.Combine(_tempDirectory.FullName, name));

    private protected async Task WriteAsync(
        DirectoryInfo directory,
        string relativePath,
        string content)
    {
        var path = Path.Combine(directory.FullName, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(
            path,
            content,
            TestContext.CancellationToken);
    }

    private protected Task<string> ReadAsync(
        DirectoryInfo directory,
        params string[] relativePath) =>
        File.ReadAllTextAsync(
            Path.Combine([directory.FullName, .. relativePath]),
            TestContext.CancellationToken);

    private protected async Task<JsonDocument> ReadReportAsync(
        DirectoryInfo target) =>
        JsonDocument.Parse(await ReadAsync(target, "migration-report.json"));

    private protected void ArrangeBasicTemplateCreation(
        string projectName)
    {
        FakeDotNet.RunDotnetCommandHandler = arguments =>
        {
            var output = GetTemplateOutput(arguments);
            output.Create();
            File.WriteAllText(
                Path.Combine(output.FullName, $"{projectName}.csproj"),
                CleanCsproj);
            File.WriteAllText(
                Path.Combine(output.FullName, "App.xaml"),
                $"<Application xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\" x:Class=\"{projectName}.App\"><Application.Resources><ResourceDictionary /></Application.Resources></Application>");
            File.WriteAllText(
                Path.Combine(output.FullName, "App.xaml.cs"),
                $"namespace {projectName}; public partial class App : global::Microsoft.UI.Xaml.Application {{ global::Microsoft.UI.Xaml.Window window; void Launch() {{ window = new MainWindow(); window.Activate(); }} }}");
            File.WriteAllText(
                Path.Combine(output.FullName, "MainWindow.xaml"),
                $"<Window xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\" x:Class=\"{projectName}.MainWindow\"><Grid Grid.Row=\"1\" /></Window>");
            File.WriteAllText(
                Path.Combine(output.FullName, "MainWindow.xaml.cs"),
                $"namespace {projectName}; public partial class MainWindow : global::Microsoft.UI.Xaml.Window {{ public MainWindow() {{ InitializeComponent(); }} }}");
            return (0, "Template created.", string.Empty);
        };
    }

    private protected static DirectoryInfo GetTemplateOutput(
        IReadOnlyList<string> arguments)
    {
        var outputIndex = arguments.ToList().IndexOf("--output");
        Assert.IsTrue(
            outputIndex >= 0 && outputIndex + 1 < arguments.Count,
            "Template command must specify --output.");
        return new DirectoryInfo(arguments[outputIndex + 1]);
    }

    private protected const string ClassicUwpCsproj = """
        <Project ToolsVersion="15.0" xmlns="http://schemas.microsoft.com/developer/msbuild/2003">
          <PropertyGroup>
            <TargetPlatformIdentifier>UAP</TargetPlatformIdentifier>
            <TargetPlatformVersion>10.0.19041.0</TargetPlatformVersion>
          </PropertyGroup>
          <ItemGroup>
            <Compile Include="**\*.cs" />
            <Page Include="**\*.xaml" Exclude="App.xaml" />
            <ApplicationDefinition Include="App.xaml" />
          </ItemGroup>
        </Project>
        """;

    private protected const string CleanCsproj = """
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup>
            <OutputType>WinExe</OutputType>
            <TargetFramework>net10.0-windows10.0.19041.0</TargetFramework>
            <UseWinUI>true</UseWinUI>
          </PropertyGroup>
        </Project>
        """;
}
