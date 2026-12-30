// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Text.RegularExpressions;

namespace WinApp.Cli.Tests;

/// <summary>
/// Guards that winapp starts every program by a full path, never by a bare program name.
/// </summary>
/// <remarks>
/// A bare name such as <c>"dotnet"</c> lets Windows pick the program from the folder winapp was started
/// in. Resolve the program first (see <c>DotNetHost</c>, <c>BuildToolsService</c>, or the System32 paths
/// used for PowerShell and <c>where.exe</c>) and launch that path.
/// </remarks>
[TestClass]
public class ProcessLaunchGuardTests
{
    private static readonly Regex s_bareProgramName = new(
        @"(?:(?<!\bstring\s+)\bFileName\s*=|new\s+ProcessStartInfo\s*\(|new\s+ProcessRunRequest\s*\(|\bLaunchExecutable\s*\(|\bProcess\s*\.\s*Start\s*\()\s*""(?<name>[^""\\/]*)""",
        RegexOptions.Compiled);

    [TestMethod]
    public void NoProductionCodeLaunchesAProgramByBareName()
    {
        var productionRoot = FindProductionRoot();
        var offenders = new List<string>();

        foreach (var file in Directory.EnumerateFiles(productionRoot, "*.cs", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(productionRoot, file);
            if (relative.Contains($"obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
                || relative.Contains($"bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var text = File.ReadAllText(file);
            foreach (Match match in s_bareProgramName.Matches(text))
            {
                var line = text.Take(match.Index).Count(c => c == '\n') + 1;
                offenders.Add($"{relative}({line}): {match.Value.Trim()}");
            }
        }

        Assert.AreEqual(
            0,
            offenders.Count,
            "Launch programs by a resolved full path, not a bare name. Offending call sites:\n"
                + string.Join("\n", offenders));
    }

    [TestMethod]
    public void TheGuardMatchesBareNamesAndAllowsPaths()
    {
        Assert.IsTrue(s_bareProgramName.IsMatch(@"FileName = ""dotnet"","));
        Assert.IsTrue(s_bareProgramName.IsMatch(@"new ProcessStartInfo(""cmd.exe"", args)"));
        Assert.IsTrue(s_bareProgramName.IsMatch(@"new ProcessRunRequest(""git"", [""status""])"));
        Assert.IsTrue(s_bareProgramName.IsMatch(@"launcher.LaunchExecutable(""dotnet"", arguments)"));
        Assert.IsTrue(s_bareProgramName.IsMatch(@"Process.Start(""notepad.exe"")"));
        Assert.IsFalse(s_bareProgramName.IsMatch(@"FileName = ""C:\\Windows\\System32\\where.exe"","));
        Assert.IsFalse(s_bareProgramName.IsMatch(@"FileName = DotNetHost.GetPath(),"));
        Assert.IsFalse(s_bareProgramName.IsMatch(@"LogFileName = ""trace"","));
        Assert.IsFalse(s_bareProgramName.IsMatch(@"internal const string FileName = ""connection.json"";"));
    }

    /// <summary>Locates <c>src\winapp-CLI\WinApp.Cli</c> by walking up from the test binaries.</summary>
    private static string FindProductionRoot()
    {
        var directory = AppContext.BaseDirectory;
        for (var i = 0; i < 8 && directory is not null; i++)
        {
            var candidate = Path.Combine(directory, "src", "winapp-CLI", "WinApp.Cli");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }

            directory = Path.GetDirectoryName(directory.TrimEnd(Path.DirectorySeparatorChar));
        }

        throw new AssertInconclusiveException(
            "The WinApp.Cli production sources were not found, so the process-launch guard could not run.");
    }
}
