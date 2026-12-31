// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics;

namespace WinApp.Cli.Services;

internal static class ProfilerSourceBuild
{
    internal const string Revision = "25abbf8c98011b49ee012d0ab6daabbc4e09c684";
    private const string Repository = "https://github.com/microsoft/microsoft-ui-xaml.git";
    private const string Requirements = "Check connectivity and install the profiler build prerequisites, then retry: Windows 11, PowerShell, Git, .NET SDK 10.0.403 or later 10.0, Visual Studio 2022/2026 (Build Tools OK) with MSBuild and both x64 and ARM64 C++ tools, and Windows SDK 10.0.26100.0.";

    internal static async Task BuildAsync(string stage, string output, string platform, CancellationToken token)
    {
        var checkout = Directory.CreateDirectory(Path.Combine(stage, "src")).FullName;
        // Resolve prerequisites only on a miss, never implicitly from the invoking project's cwd.
        string? FindTool(string name) => (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
            .Select(dir => dir.Trim('"')).Where(Path.IsPathFullyQualified)
            .Select(dir => Path.Combine(dir, name)).FirstOrDefault(File.Exists);
        var git = FindTool("git.exe") ?? throw new FileNotFoundException($"Git was not found on PATH. {Requirements}");
        var powershell = FindTool("pwsh.exe") ?? Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        if (!File.Exists(powershell) || FindTool("dotnet.exe") is null) { throw new FileNotFoundException(Requirements); }
        Console.Error.WriteLine("Building the pinned WinUI Profiler for first use...");
        Task<string> Git(params string[] args) => RunAsync(git, checkout, ["-c", "core.hooksPath=NUL", .. args], token,
            capture: args[0] == "rev-parse");
        await Git("init", "--quiet", "--template=");
        await Git("remote", "add", "origin", Repository);
        await Git("sparse-checkout", "set", "--no-cone", "/tools/WinUIProfiler/", "/LICENSE", "/NOTICE.md");
        await Git("fetch", "--no-tags", "--no-recurse-submodules", "--depth=1", "--filter=blob:none", "origin", Revision);
        await Git("checkout", "--quiet", "--detach", Revision);
        if ((await Git("rev-parse", "HEAD")).Trim() != Revision)
        {
            throw new InvalidDataException("The fetched WinUI revision did not match the pinned commit. Check the Git connection and retry.");
        }
        var root = Path.Combine(checkout, "tools", "WinUIProfiler");
        await RunAsync(powershell, root, ["-NoLogo", "-NoProfile", "-NonInteractive", "-File", Path.Combine(root, "scripts", "Build-Cli.ps1"),
            "-Configuration", "Release", "-Platform", platform, "-Publish", "-OutputDirectory", output], token);
        foreach (var notice in new[] { "LICENSE", "NOTICE.md" }) { File.Copy(Path.Combine(checkout, notice), Path.Combine(output, notice)); }
    }

    private static async Task<string> RunAsync(string exe, string cwd, string[] args, CancellationToken token, bool capture = false)
    {
        var info = new ProcessStartInfo(exe)
        {
            WorkingDirectory = cwd, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        foreach (var arg in args) { info.ArgumentList.Add(arg); }
        // Git may have been invoked from a hook with repository selection exported.
        foreach (var key in info.Environment.Keys.Where(k => k.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
        {
            info.Environment.Remove(key);
        }
        info.Environment["GIT_TERMINAL_PROMPT"] = "0";
        info.Environment["MSBUILDDISABLENODEREUSE"] = "1";
        info.Environment["DOTNET_CLI_USE_MSBUILD_SERVER"] = "0";
        token.ThrowIfCancellationRequested();
        using var process = Process.Start(info) ?? throw new IOException($"Could not start {exe}. {Requirements}");
        process.StandardInput.Close();
        var result = capture ? process.StandardOutput.ReadToEndAsync() : Task.FromResult("");
        var drains = Task.WhenAll(Drain(process.StandardError), capture ? result : Drain(process.StandardOutput));
        try { await process.WaitForExitAsync(token); }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { /* Already exited. */ }
            await process.WaitForExitAsync();
            throw;
        }
        finally { await drains; }
        if (process.ExitCode != 0) { throw new IOException($"{Path.GetFileName(exe)} exited with code {process.ExitCode}. {Requirements}"); }
        return await result;

        static async Task Drain(StreamReader reader)
        {
            while (await reader.ReadLineAsync() is { } line) { await Console.Error.WriteLineAsync(line); }
        }
    }
}
