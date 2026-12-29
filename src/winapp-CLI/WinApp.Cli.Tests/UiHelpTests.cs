// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.CommandLine;
using System.Text.Json;
using System.Text.RegularExpressions;
using WinApp.Cli.Commands;
using WinApp.Cli.Helpers;

namespace WinApp.Cli.Tests;

[TestClass]
public class UiHelpTests : BaseCommandTests
{
    private UiCommand UiGroup => GetRequiredService<WinAppRootCommand>().Subcommands.OfType<UiCommand>().Single();

    [TestMethod]
    public void AllUiCommands_AreInExactlyOneHelpCategory()
    {
        var categorized = UiCommand.HelpCategories.SelectMany(c => c.CommandTypes).ToList();
        Assert.AreAllDistinct(categorized, "A ui command is listed in more than one help category.");

        foreach (var command in UiGroup.Subcommands.Where(c => !c.Hidden))
        {
            Assert.Contains(command.GetType(), categorized,
                $"'winapp ui {command.Name}' is not in any help category. Add it to UiCommand.HelpCategories.");
        }
    }

    [TestMethod]
    public void EveryUiCommand_HasExamplesThatParseAgainstIt()
    {
        var root = GetRequiredService<WinAppRootCommand>();
        foreach (var command in UiGroup.Subcommands.Where(command => command is not ICompactHelpGroup))
        {
            Assert.IsInstanceOfType<IHelpExamples>(command, $"'winapp ui {command.Name}' needs help examples (IHelpExamples).");
            var examples = ((IHelpExamples)command).Examples;
            Assert.IsTrue(examples.Count is >= 1 and <= 3, $"'winapp ui {command.Name}' should have 1-3 examples.");

            foreach (var example in examples)
            {
                var tokens = Tokenize(example);
                Assert.AreSequenceEqual(new[] { "winapp", "ui", command.Name }, tokens.Take(3).ToArray(),
                    $"Example '{example}' must start with 'winapp ui {command.Name}'.");
                foreach (var token in tokens)
                {
                    Assert.DoesNotMatchRegex(new Regex("^[a-z]+-[a-z0-9]+-[0-9a-f]{4}$"), token,
                        $"Example '{example}' uses a real slug; use <selector>.");
                }

                var parsed = root.Parse(tokens.Skip(1).Select(SubstitutePlaceholder).ToArray());
                Assert.IsEmpty(parsed.Errors,
                    $"Example '{example}' does not parse: {string.Join("; ", parsed.Errors.Select(e => e.Message))}");
                Assert.AreSame(command, parsed.CommandResult.Command, $"Example '{example}' parsed as a different command.");
            }
        }
    }

    [TestMethod]
    public async Task UiGroupHelp_IsCompactPlainTextWithGoldenPathFirst()
    {
        var exitCode = await ParseAndInvokeWithCaptureAsync(GetRequiredService<WinAppRootCommand>(), ["ui", "--help"]);

        Assert.AreEqual(0, exitCode);
        var output = TestAnsiConsole.Output.Replace("\r\n", "\n");
        Assert.IsLessThanOrEqualTo(3072, TestAnsiConsole.Output.Length, $"'winapp ui --help' grew to {TestAnsiConsole.Output.Length} chars.");
        Assert.IsFalse(output.Any(c => c is '╭' or '│' or '─' or '\u001b'), "ui help must be plain text.");
        Assert.IsTrue(output.StartsWith("winapp ui - ", StringComparison.Ordinal));
        Assert.IsLessThan(output.IndexOf("\nDiscover", StringComparison.Ordinal),
            output.IndexOf("winapp ui inspect -a <app> --interactive", StringComparison.Ordinal),
            "The golden path must come before the command list.");
        foreach (var (category, _) in UiCommand.HelpCategories)
        {
            Assert.Contains("\n" + category + "\n", output);
        }

        Assert.DoesNotContain("--json", output);
        Assert.Contains("--expect-sandbox <guid>", output);
    }

    [TestMethod]
    public async Task EveryUiCommandHelp_CollapsesGlobalOptionsToOneLine()
    {
        foreach (var command in UiGroup.Subcommands.Where(command => command is not ICompactHelpGroup))
        {
            var output = CompactHelpRenderer.Render(command).Replace("\r\n", "\n");

            Assert.IsTrue(output.StartsWith($"winapp ui {command.Name} - ", StringComparison.Ordinal), output);
            Assert.Contains("\nExamples:\n", output);
            Assert.AreEqual(1, Regex.Count(output, "^Global options:", RegexOptions.Multiline), command.Name);
            Assert.Contains("--expect-sandbox <guid>", output, command.Name);
            Assert.DoesNotContain("--verbose", output, command.Name);
            Assert.DoesNotContain("--quiet", output, command.Name);
            Assert.DoesNotMatchRegex(new Regex(@"^\s+--cli-schema", RegexOptions.Multiline), output, command.Name);
            Assert.DoesNotContain("--caller", output, command.Name);
        }

        var exitCode = await ParseAndInvokeWithCaptureAsync(GetRequiredService<WinAppRootCommand>(), ["ui", "invoke", "--help"]);
        Assert.AreEqual(0, exitCode);
        Assert.StartsWith("winapp ui invoke - ", TestAnsiConsole.Output);
    }

    [TestMethod]
    public void ExplorationHelp_ListsStepsAndEveryStepExampleParses()
    {
        var root = GetRequiredService<WinAppRootCommand>();
        var exploration = UiGroup.Subcommands.OfType<UiExploreCommand>().Single();
        var output = CompactHelpRenderer.Render(exploration);
        Assert.Contains("Run your checks", output);
        foreach (var step in exploration.Subcommands)
        {
            Assert.Contains($"\n  {step.Name} ", output);
            foreach (var example in ((IHelpExamples)step).Examples)
            {
                Assert.AreSame(step, CompactCommandHelpTests.AssertParses(root, example).CommandResult.Command);
            }
            Assert.IsTrue(TargetUiRequirements.For(step.Parse([])).LocalOnly);
        }
    }

    [TestMethod]
    public async Task RootHelp_ShowsQuickStartBeforeAllCommands()
    {
        await ParseAndInvokeWithCaptureAsync(GetRequiredService<WinAppRootCommand>(), ["--help"]);
        var output = TestAnsiConsole.Output;
        var quickStart = output.IndexOf("Quick start:", StringComparison.Ordinal);
        var allCommands = output.IndexOf("All commands:", StringComparison.Ordinal);
        Assert.IsGreaterThanOrEqualTo(0, quickStart, output);
        Assert.IsLessThan(allCommands, quickStart);
        Assert.IsLessThan(output.IndexOf("Set Up & Run", StringComparison.Ordinal), allCommands);
        foreach (var step in CustomHelpAction.QuickStart.SelectMany(g => g.Steps))
        {
            Assert.Contains(step.Command, output);
        }
    }

    [TestMethod]
    public void RootHelp_QuickStartCommandsParse()
    {
        var root = GetRequiredService<WinAppRootCommand>();
        foreach (var step in CustomHelpAction.QuickStart.SelectMany(g => g.Steps))
        {
            CompactCommandHelpTests.AssertParses(root, step.Command);
        }
    }

    [TestMethod]
    public async Task OtherCommandGroups_UseTheSameLayout()
    {
        await ParseAndInvokeWithCaptureAsync(GetRequiredService<WinAppRootCommand>(), ["cert", "--help"]);
        var output = TestAnsiConsole.Output.Replace("\r\n", "\n");
        Assert.StartsWith("winapp cert - ", output);
        Assert.Contains("\nCommands:\n  generate ", output);
        Assert.Contains(CompactHelpRenderer.LocalGlobalOptionsLine, output);
    }

    [TestMethod]
    [DataRow("dump", new[] { "inspect" })]
    [DataRow("tree", new[] { "inspect" })]
    [DataRow("snapshot", new[] { "inspect" })]
    [DataRow("find", new[] { "search" })]
    [DataRow("query", new[] { "search" })]
    [DataRow("type", new[] { "send-keys" })]
    [DataRow("read", new[] { "get-value" })]
    [DataRow("windows", new[] { "list-windows" })]
    [DataRow("wait", new[] { "wait-for" })]
    [DataRow("press", new[] { "invoke" })]
    [DataRow("lst-windows", new[] { "list-windows" })]
    [DataRow("Inspect", new[] { "inspect" })]
    [DataRow("xyzzy", new string[0])]
    public void Suggest_UsesSynonymsThenEditDistance(string token, string[] expected)
    {
        var suggestions = UnknownGroupCommand.Suggest(token, UiGroup);
        Assert.IsLessThanOrEqualTo(2, suggestions.Length);
        Assert.AreSequenceEqual(expected, suggestions.Take(expected.Length).ToArray());
        if (expected.Length == 0)
        {
            Assert.IsEmpty(suggestions);
        }
    }

    [TestMethod]
    [DoNotParallelize]
    public async Task UnknownCommand_FailsWithSuggestionEvenWithHelp()
    {
        var (stdout, stderr, exitCode) = await InvokeProgramAsync(["ui", "dump", "--help"]);

        Assert.AreEqual(1, exitCode);
        Assert.IsTrue(string.IsNullOrWhiteSpace(stdout), stdout);
        Assert.StartsWith("Unknown command 'dump'. Did you mean 'inspect'?", stderr);
        Assert.Contains("Run 'winapp ui --help' for the full list.", stderr);
        Assert.DoesNotContain("Commands:", stderr, "A suggestion replaces the command list.");
        Assert.DoesNotContain("Discover", stderr, "The full help must not be printed.");
    }

    [TestMethod]
    public void UnknownCommand_Text_ListsCommandsOnlyWithoutSuggestion_AndEscapesControlCharacters()
    {
        using var writer = new StringWriter();
        UnknownGroupCommand.WriteText(writer, "x\u001b]0;owned\u0007", [], GetRequiredService<UiCommand>());

        var text = writer.ToString();
        Assert.StartsWith("Unknown command 'x\\u001b]0;owned\\u0007'.", text);
        Assert.Contains("Commands: ", text);
        Assert.IsFalse(text.Any(c => c is '\u001b' or '\u0007'), "Control characters must not reach the terminal.");
    }

    [TestMethod]
    [DoNotParallelize]
    public async Task UnknownCommand_Json_EmitsEnvelopeWithSuggestionsBeforeRouting()
    {
        var (stdout, stderr, exitCode) = await InvokeProgramAsync(
            ["ui", "dump", "--help", "--json", "--on", "sandbox"]);

        Assert.AreEqual(1, exitCode);
        Assert.IsTrue(string.IsNullOrWhiteSpace(stdout), stdout);
        using var document = JsonDocument.Parse(stderr);
        var error = document.RootElement.GetProperty("error");
        Assert.AreEqual(UiJsonError.CodeInvalidArguments, error.GetProperty("code").GetString());
        Assert.AreEqual("Unknown command 'dump'.", error.GetProperty("message").GetString());
        Assert.AreEqual("inspect", error.GetProperty("suggestions")[0].GetString());
        Assert.AreEqual(UnknownGroupCommand.RecoveryHint(UiGroup), error.GetProperty("recoveryHint").GetString());
    }

    [TestMethod]
    [DoNotParallelize]
    public async Task UnknownCommand_JsonFalse_StaysText()
    {
        var (_, stderr, exitCode) = await InvokeProgramAsync(["ui", "dump", "--json=false"]);

        Assert.AreEqual(1, exitCode);
        Assert.StartsWith("Unknown command 'dump'.", stderr);
    }

    [TestMethod]
    [DoNotParallelize]
    public async Task UnknownCommand_OnlyCommandPositionIsChecked()
    {
        var (_, stderr, exitCode) = await InvokeProgramAsync(["ui", "invoke", "--help"]);

        Assert.AreEqual(0, exitCode);
        Assert.DoesNotContain("Unknown command", stderr);
    }

    [TestMethod]
    [DoNotParallelize]
    public async Task MissingOptionValue_PointsToHelpInsteadOfPrintingIt()
    {
        var (stdout, stderr, exitCode) = await InvokeProgramAsync(["ui", "invoke", "Cancel", "-w"]);

        Assert.AreEqual(1, exitCode);
        Assert.Contains("'-w'", stderr);
        Assert.Contains("Run 'winapp ui invoke --help' for usage.", stderr);
        Assert.DoesNotContain("Examples:", stdout + stderr);
    }

    [TestMethod]
    [DoNotParallelize]
    public async Task DevToolsMissingRequiredOption_PointsToHelpInsteadOfPrintingIt()
    {
        // `comments add` accepts no --text when --id re-anchors, so `update --status` is the required-option case.
        var (stdout, stderr, exitCode) = await InvokeProgramAsync(["devtools", "comments", "update", "c1", "-a", "1"]);

        Assert.AreEqual(1, exitCode);
        Assert.Contains("'--status'", stderr);
        Assert.Contains("Run 'winapp devtools comments update --help' for usage.", stderr);
        Assert.DoesNotContain("Usage:", stdout + stderr);
    }

    [TestMethod]
    [DoNotParallelize]
    public async Task BareUiGroup_StillShowsItsHelp()
    {
        var (stdout, stderr, exitCode) = await InvokeProgramAsync(["ui"]);

        Assert.AreEqual(1, exitCode);
        Assert.Contains("Discover", stdout + stderr);
        Assert.DoesNotContain("Unknown command", stderr);
    }

    [TestMethod]
    [DoNotParallelize]
    [DataRow("-a", "Notepad")]
    [DataRow("--", "inspect")]
    public async Task MissingCommand_IsNotReportedAsUnknown(string first, string second)
    {
        var (_, stderr, exitCode) = await InvokeProgramAsync(["ui", first, second]);

        Assert.AreEqual(1, exitCode);
        Assert.DoesNotContain("Unknown command", stderr);
    }

    private static string SubstitutePlaceholder(string token) => token
        .Replace("<hwnd>", "4242")
        .Replace("<app>", "app")
        .Replace("<selector>", "sel")
        .Replace("<text>", "text");

    private static List<string> Tokenize(string commandLine)
    {
        var tokens = new List<string>();
        foreach (Match match in Regex.Matches(commandLine, "\"([^\"]*)\"|(\\S+)"))
        {
            tokens.Add(match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value);
        }
        return tokens;
    }
}
