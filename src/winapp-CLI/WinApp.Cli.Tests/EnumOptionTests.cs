// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.CommandLine;
using System.CommandLine.Completions;
using System.Text.Json;
using WinApp.Cli.Commands;
using WinApp.Cli.Models;
using WinApp.Cli.Services;

namespace WinApp.Cli.Tests;

[TestClass]
public class EnumOptionTests : BaseCommandTests
{
    [TestMethod]
    public void BareAudioOption_DefaultsCorrectlyForAppAndDesktop()
    {
        var root = GetRequiredService<WinAppRootCommand>();
        var parsed = root.Parse(["ui", "record", "-a", "notepad", "--audio"]);

        Assert.IsEmpty(parsed.Errors, string.Join("; ", parsed.Errors.Select(e => e.Message)));
        Assert.IsNull(parsed.GetValue(UiRecordCommand.AudioOption));
        Assert.AreEqual(RecordAudioMode.App, UiRecordOptionValidator.ResolveAudio(parsed, desktop: false));
        Assert.AreEqual(RecordAudioMode.System, UiRecordOptionValidator.ResolveAudio(parsed, desktop: true));
    }

    [TestMethod]
    [DataRow(new[] { "package", ".", "--generate-cert", "--if-exists", "1" }, "--if-exists must be 'error', 'overwrite' or 'skip', not '1'.")]
    [DataRow(new[] { "cert", "generate", "--if-exists", "0" }, "--if-exists must be 'error', 'overwrite' or 'skip', not '0'.")]
    [DataRow(new[] { "manifest", "generate", "--template", "0" }, "--template must be 'packaged' or 'sparse', not '0'.")]
    [DataRow(new[] { "init", "--setup-sdks", "2" }, "--setup-sdks must be 'stable', 'preview', 'experimental' or 'none', not '2'.")]
    [DataRow(new[] { "run", ".", "--devtools", "1" }, "--devtools must be 'on', 'off' or 'headless', not '1'.")]
    [DataRow(new[] { "ui", "record", "-a", "notepad", "--audio", "0" }, "--audio must be 'app' or 'system', not '0'.")]
    public void NumericValues_AreRejectedWithCleanMessage(string[] args, string expectedMessage)
    {
        var root = GetRequiredService<WinAppRootCommand>();
        var parsed = root.Parse(args);

        Assert.IsNotEmpty(parsed.Errors, "Numeric enum values must be rejected.");
        var combined = string.Join("; ", parsed.Errors.Select(e => e.Message));
        Assert.Contains(expectedMessage, combined);
        Assert.DoesNotContain("WinApp.Cli.", combined);
    }

    [TestMethod]
    public void CaseInsensitiveEnumValues_AreAccepted()
    {
        var root = GetRequiredService<WinAppRootCommand>();

        var packageParsed = root.Parse(["package", ".", "--if-exists", "Overwrite"]);
        Assert.IsEmpty(packageParsed.Errors);
        Assert.AreEqual(IfExists.Overwrite, packageParsed.GetValue(PackageCommand.IfExistsOption));

        var audioParsed = root.Parse(["ui", "record", "-a", "notepad", "--audio", "SYSTEM"]);
        Assert.IsEmpty(audioParsed.Errors);
        Assert.AreEqual(RecordAudioSource.System, audioParsed.GetValue(UiRecordCommand.AudioOption));
    }

    [TestMethod]
    [DoNotParallelize]
    public async Task UiRecord_InvalidAudioValue_IncludesElementOrderHint_TextAndJson()
    {
        var (stdout, stderr, exitCode) = await InvokeProgramAsync(["ui", "record", "-a", "notepad", "--audio", "IncButton"]);

        Assert.AreEqual(1, exitCode);
        Assert.AreEqual(string.Empty, stdout.Trim());
        Assert.Contains(
            "--audio must be 'app' or 'system', not 'IncButton'. To record an element, put it before the options: winapp ui record IncButton -a <app> --audio",
            stderr);
        Assert.Contains("Run 'winapp ui record --help' for usage.", stderr);
        Assert.DoesNotContain("WinApp.Cli.", stderr);

        var (jsonStdout, jsonStderr, jsonExitCode) = await InvokeProgramAsync(
            ["ui", "record", "-a", "notepad", "--audio", "IncButton", "--json"]);

        Assert.AreEqual(1, jsonExitCode);
        Assert.AreEqual(string.Empty, jsonStdout.Trim());
        using var document = JsonDocument.Parse(jsonStderr);
        var message = document.RootElement.GetProperty("error").GetProperty("message").GetString();
        Assert.AreEqual(
            "--audio must be 'app' or 'system', not 'IncButton'. To record an element, put it before the options: winapp ui record IncButton -a <app> --audio",
            message);
    }

    [TestMethod]
    public void UiRecord_InvalidAudioValueWithSpaces_QuotesSelectorInHint()
    {
        var root = GetRequiredService<WinAppRootCommand>();
        var parsed = root.Parse(["ui", "record", "-a", "notepad", "--audio", "Save As..."]);

        Assert.IsNotEmpty(parsed.Errors);
        var combined = string.Join("; ", parsed.Errors.Select(e => e.Message));
        Assert.AreEqual(
            "--audio must be 'app' or 'system', not 'Save As...'. To record an element, put it before the options: winapp ui record 'Save As...' -a <app> --audio",
            combined);
    }

    [TestMethod]
    public void TargetRecord_InvalidAudioValue_DoesNotEmitUiRecordHint()
    {
        var root = GetRequiredService<WinAppRootCommand>();
        var parsed = root.Parse(["target", "record", "sandbox", "--audio", "bogus"]);

        Assert.IsNotEmpty(parsed.Errors);
        var combined = string.Join("; ", parsed.Errors.Select(e => e.Message));
        Assert.AreEqual("--audio must be 'app' or 'system', not 'bogus'.", combined);
        Assert.DoesNotContain("winapp ui record", combined);
    }

    [TestMethod]
    [DoNotParallelize]
    [DataRow(new[] { "cert", "generate", "--json", "--if-exists", "bogus" }, "--if-exists must be 'error', 'overwrite' or 'skip', not 'bogus'.")]
    [DataRow(new[] { "cert", "generate", "--json", "--if-exists", "2" }, "--if-exists must be 'error', 'overwrite' or 'skip', not '2'.")]
    [DataRow(new[] { "cert", "generate", "--json", "--if-exists" }, "--if-exists needs a value: 'error', 'overwrite' or 'skip'.")]
    public async Task CertGenerate_Json_InvalidOrMissingIfExists_ReturnsFlatJsonError(string[] args, string expectedMessage)
    {
        var (stdout, stderr, exitCode) = await InvokeProgramAsync(args);

        Assert.AreEqual(1, exitCode);
        Assert.AreEqual(string.Empty, stderr.Trim());
        using var document = JsonDocument.Parse(stdout);
        Assert.AreEqual(expectedMessage, document.RootElement.GetProperty("error").GetString());
    }

    [TestMethod]
    [DoNotParallelize]
    [DataRow(new[] { "manifest", "generate", "--cli-schema", "--template" }, "generate")]
    [DataRow(new[] { "cert", "generate", "--cli-schema", "--json", "--if-exists", "bogus" }, "generate")]
    [DataRow(new[] { "run", ".", "--cli-schema", "--json", "--devtools" }, "run")]
    public async Task CliSchema_WithEnumParseError_PrintsSchemaAndExitsZero(string[] args, string expectedCommandName)
    {
        var (stdout, _, exitCode) = await InvokeProgramAsync(args);

        Assert.AreEqual(0, exitCode);
        using var document = JsonDocument.Parse(stdout);
        Assert.AreEqual(expectedCommandName, document.RootElement.GetProperty("name").GetString());
    }

    [TestMethod]
    [DoNotParallelize]
    public async Task NonUiCommand_InvalidEnumValue_PrintsSingleLineAndHelpPointer_NoFullHelp()
    {
        var (stdout, stderr, exitCode) = await InvokeProgramAsync(
            ["package", _tempDirectory.FullName, "--generate-cert", "--if-exists", "bogus"]);

        Assert.AreEqual(1, exitCode);
        Assert.DoesNotContain("Usage:", stdout + stderr);
        Assert.Contains("--if-exists must be 'error', 'overwrite' or 'skip', not 'bogus'.", stderr);
        Assert.Contains("Run 'winapp package --help' for usage.", stderr);
        Assert.DoesNotContain("WinApp.Cli.", stderr);
    }

    [TestMethod]
    public void EveryEnumOptionInCommandTree_UsesLowercaseHelpNameCompletionsAndCleanErrors()
    {
        var root = GetRequiredService<WinAppRootCommand>();
        var enumOptionsChecked = 0;

        foreach (var (path, command) in EnumerateCommands(root, []))
        {
            foreach (var option in command.Options)
            {
                var underlying = Nullable.GetUnderlyingType(option.ValueType) ?? option.ValueType;
                if (!underlying.IsEnum)
                {
                    continue;
                }

                enumOptionsChecked++;
                var expectedLower = Enum.GetNames(underlying).Select(n => n.ToLowerInvariant()).ToArray();
                Assert.AreEqual(string.Join('|', expectedLower), option.HelpName,
                    $"Enum option '{string.Join(' ', path)} {option.Name}' must use lowercase HelpName.");

                var completions = option.GetCompletions(CompletionContext.Empty).Select(c => c.Label).ToArray();
                Assert.AreSequenceEqual(expectedLower, completions, SequenceOrder.InAnyOrder,
                    $"Enum option '{string.Join(' ', path)} {option.Name}' must offer lowercase completions.");

                var parseResult = root.Parse([.. path, option.Name, "__invalid_enum_value__"]);
                Assert.IsNotEmpty(parseResult.Errors,
                    $"Enum option '{string.Join(' ', path)} {option.Name}' must fail on invalid value.");
                var combined = string.Join("; ", parseResult.Errors.Select(e => e.Message));
                Assert.DoesNotContain(underlying.FullName ?? underlying.Name, combined,
                    $"Enum option '{string.Join(' ', path)} {option.Name}' must not leak CLR type name.");
                Assert.Contains($"{option.Name} must be ", combined,
                    $"Enum option '{string.Join(' ', path)} {option.Name}' must use EnumOption.Configure.");
            }
        }

        Assert.IsGreaterThanOrEqualTo(7, enumOptionsChecked, "Expected at least 7 enum options in the command tree.");
    }

    private static IEnumerable<(string[] Path, Command Command)> EnumerateCommands(Command command, string[] path)
    {
        yield return (path, command);
        foreach (var sub in command.Subcommands)
        {
            foreach (var item in EnumerateCommands(sub, [.. path, sub.Name]))
            {
                yield return item;
            }
        }
    }
}
