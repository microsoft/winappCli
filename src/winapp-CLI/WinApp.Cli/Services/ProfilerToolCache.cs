// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Runtime.InteropServices;

namespace WinApp.Cli.Services;

internal sealed class ProfilerToolCache(IWinappDirectoryService directories)
{
    internal const string Executable = "WinUIProfiler.Cli.exe";
    private const string Receipt = ".winapp-complete";
    internal Func<string, string, string, CancellationToken, Task> Build { get; init; } = ProfilerSourceBuild.BuildAsync;

    internal async Task<string> ResolveAsync(CancellationToken token)
    {
        var arch = RuntimeInformation.ProcessArchitecture switch
        {
            Architecture.X64 => "x64", Architecture.Arm64 => "ARM64",
            _ => throw new PlatformNotSupportedException("Run the x64 or ARM64 version of WinApp on Windows 11 to use WinUI Profiler."),
        };
        var root = Path.Combine(directories.GetGlobalWinappDirectory().FullName, "tools", "WinUIProfiler");
        var key = $"{ProfilerSourceBuild.Revision}-{arch}";
        var entry = Path.Combine(root, key);
        var exe = Path.Combine(entry, Executable);
        if (IsComplete(entry, key)) { return exe; }
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) { throw new PlatformNotSupportedException("Use Windows 11 to build WinUI Profiler."); }
        Directory.CreateDirectory(root);
        using var lease = await AcquireAsync(entry + ".lock", token);
        if (IsComplete(entry, key)) { return exe; }

        var stage = Directory.CreateDirectory(Path.Combine(root, Path.GetRandomFileName())).FullName;
        try
        {
            var output = Directory.CreateDirectory(Path.Combine(stage, "out")).FullName;
            await Build(stage, output, arch, token);
            var files = Inventory(output);
            if (!HasRequiredFiles(files)) { throw new InvalidDataException("The profiler build is incomplete. Check the build diagnostics and retry."); }
            File.WriteAllLines(Path.Combine(output, Receipt), Describe(key, files));
            token.ThrowIfCancellationRequested();
            // Move a damaged entry aside only once its replacement is complete. A failed
            // repair must not delete pre-existing files (including an unrelated directory).
            var previous = Directory.Exists(entry) ? entry + ".invalid-" + Guid.NewGuid().ToString("N") : null;
            if (previous != null) { Directory.Move(entry, previous); }
            try { Directory.Move(output, entry); }
            catch
            {
                if (previous != null) { Directory.Move(previous, entry); }
                throw;
            }
            return exe;
        }
        finally
        {
            try
            {
                // Git object files can be read-only on Windows.
                foreach (var file in Directory.EnumerateFiles(stage, "*", new EnumerationOptions
                    { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false }))
                {
                    if ((File.GetAttributes(file) & FileAttributes.ReadOnly) != 0) { File.SetAttributes(file, FileAttributes.Normal); }
                }
                Directory.Delete(stage, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine($"Could not remove profiler staging directory '{stage}': {ex.Message}");
            }
        }
    }

    private static async Task<FileStream> AcquireAsync(string path, CancellationToken token)
    {
        while (true)
        {
            token.ThrowIfCancellationRequested();
            try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException ex) when ((ex.HResult & 0xffff) is 32 or 33) { await Task.Delay(100, token); }
        }
    }

    private static bool IsComplete(string dir, string key)
    {
        var receipt = Path.Combine(dir, Receipt);
        if (!File.Exists(receipt)) { return false; }
        try
        {
            var files = Inventory(dir);
            return HasRequiredFiles(files) && File.ReadLines(receipt).SequenceEqual(Describe(key, files));
        }
        catch (IOException) { return false; }
    }

    private static Dictionary<string, long> Inventory(string dir) => new DirectoryInfo(dir)
        .EnumerateFiles("*", SearchOption.AllDirectories).Where(f => f.FullName != Path.Combine(dir, Receipt))
        .ToDictionary(f => Path.GetRelativePath(dir, f.FullName).Replace('\\', '/'), f => f.Length, StringComparer.OrdinalIgnoreCase);

    private static IEnumerable<string> Describe(string key, Dictionary<string, long> files) =>
        files.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => FormattableString.Invariant($"{pair.Value}\t{pair.Key}")).Prepend(key);

    private static bool HasRequiredFiles(Dictionary<string, long> files) => RequiredFiles().All(f => files.GetValueOrDefault(f) > 0);

    internal static IEnumerable<string> RequiredFiles()
    {
        foreach (var file in new[] { Executable, "WinUIProfiler.Cli.dll", "WinUIProfiler.Cli.deps.json", "WinUIProfiler.Cli.runtimeconfig.json",
            "coreclr.dll", "hostpolicy.dll", "WinUIProfiler.Native.dll", "ConnectionPayloads/manifest.json", "NativeLauncher/manifest.json", "LICENSE", "NOTICE.md" }) { yield return file; }
        foreach (var arch in new[] { "x64", "ARM64" })
        {
            yield return $"ConnectionPayloads/{arch}/WinUIProfiler.Injector.exe";
            yield return $"ConnectionPayloads/{arch}/WinUIProfiler.Tap.dll";
            yield return $"NativeLauncher/{arch}/ProfilerLauncher.exe";
            yield return $"NativeLauncher/{arch}/ProfilerRedirect.dll";
            yield return $"NativeLauncher/{arch}/DETOURS-LICENSE.md";
        }
    }
}
