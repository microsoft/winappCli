// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.CommandLine;
using System.CommandLine.Invocation;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Spectre.Console;
using WinApp.Cli.ExecutionTargets.Abstractions;
using WinApp.Cli.ExecutionTargets.HyperV;
using WinApp.Cli.ExecutionTargets.Orchestration;

namespace WinApp.Cli.Commands;

/// <summary>
/// Pairs this host with a Hyper-V VM running <c>winapp target serve</c> over native <c>AF_HYPERV</c>.
/// Reads the 32-byte pairing key from a hidden prompt or stdin (never a CLI flag), verifies live
/// connectivity over <see cref="GuestSecureChannel"/>, and persists the key with DPAPI.
/// Visible in CLI help; excluded from <c>winapp-npm</c>'s generated JS wrappers.
/// </summary>
internal sealed class TargetPairCommand : Command, IShortDescription
{
    public string ShortDescription => "Pair this host with a Hyper-V VM running winapp target serve";

    public static Argument<string> SelectorArgument { get; } = TargetVerb.NewSelectorArgument();

    public TargetPairCommand()
        : base(
            "pair",
            "Pair this host with a Hyper-V VM running 'winapp target serve'. " +
            "Reads the pairing key from a hidden prompt or redirected standard input, verifies connectivity, and saves it encrypted for the current user.")
    {
        Arguments.Add(SelectorArgument);
        Options.Add(WinAppRootCommand.JsonOption);
    }

    public sealed class Handler(
        IHyperVVmResolver vmResolver,
        IHyperVPairingStore pairingStore,
        IAnsiConsole console)
        : AsynchronousCommandLineAction
    {
        /// <summary>Test-only connect VM ID override (for example <see cref="HyperVSocketEndpoint.HvGuidLoopback"/>).</summary>
        internal Guid? ConnectVmIdOverride { get; set; }

        /// <summary>Test seam for host GuestCommunicationServices check/inline registration.</summary>
        internal Func<Guid, bool> EnsureServiceRegistered { get; set; } = HyperVSocketEndpoint.TryRegisterServiceOnHost;

        public override async Task<int> InvokeAsync(
            ParseResult parseResult,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(parseResult);

            var json = parseResult.GetValue(WinAppRootCommand.JsonOption);

            ExecutionTargetRef canonical;
            try
            {
                var parsed = ExecutionTargetSelector.Parse(parseResult.GetValue(SelectorArgument));
                if (parsed.Kind != ExecutionTargetRef.HyperVKind)
                {
                    throw ExecutionTargetException.Create(
                        ExecutionTargetErrorCodes.TargetInvalid,
                        $"'winapp target pair' only applies to Hyper-V targets, not '{parsed.Selector}'.",
                        userAction: "Specify a Hyper-V target as 'hyperv:<vm-name-or-guid>'.",
                        example: "winapp target pair hyperv:Win11Dev");
                }

                canonical = vmResolver.ResolveCanonicalTarget(parsed);
            }
            catch (ExecutionTargetException ex)
            {
                return TargetOutput.RejectSelection(console, json, ex.Error);
            }

            var serviceId = HyperVSocketEndpoint.ResolveServiceId();
            // Skip registry prerequisite only for loopback unit tests.
            if (ConnectVmIdOverride != HyperVSocketEndpoint.HvGuidLoopback && !EnsureServiceRegistered(serviceId))
            {
                var regCommand = HyperVSocketEndpoint.RegistrationPowerShellCommand(serviceId);
                return TargetOutput.Fail(console, json, ExecutionTargetException.Create(
                    HyperVErrorCodes.Unsupported,
                    $"Hyper-V socket service GUID {serviceId:D} is not registered on this host.",
                    userAction: "Run this command once in an elevated (Administrator) PowerShell terminal, then retry:",
                    nextCommand: new ExecutionTargetNextCommand { Command = regCommand, Advisory = true }).Error);
            }

            var rawKey = ReadSecret("Enter pairing key from 'winapp target serve': ", json);
            if (!HyperVDpapiKeyFile.TryParseKey(rawKey, out var keyBytes))
            {
                return TargetOutput.RejectOptions(console, json, ExecutionTargetException.Create(
                    ExecutionTargetErrorCodes.TargetInvalidArguments,
                    "Invalid pairing key format. Expected the pairing key printed by 'winapp target serve'.",
                    userAction: "Copy the pairing key from 'winapp target serve' inside the VM and retry.").Error);
            }

            try
            {
                var vmGuid = Guid.Parse(canonical.Id);
                var connectVmId = ConnectVmIdOverride ?? vmGuid;

                var connection = await HyperVTargetBackend.ConnectWithKeyAsync(
                    connectVmId,
                    serviceId,
                    keyBytes,
                    HyperVTargetBackend.ConnectTimeout,
                    cancellationToken).ConfigureAwait(false);

                await using var channel = new GuestCommandChannel(connection.Transport, connection.Epoch);
                channel.Start();
                var capabilities = await channel.GetCapabilitiesAsync(cancellationToken).ConfigureAwait(false);

                pairingStore.SaveKey(canonical, keyBytes);

                if (json)
                {
                    console.Profile.Out.Writer.WriteLine(JsonSerializer.Serialize(
                        new TargetPairOutput
                        {
                            ExecutionTarget = ExecutionTargetScope.For(canonical, connection.Epoch),
                            KeyId = HyperVDpapiKeyFile.ComputeKeyId(keyBytes),
                            Architecture = capabilities.Architecture,
                        },
                        TargetPairJsonContext.Default.TargetPairOutput));
                }
                else
                {
                    var label = canonical.DisplayName is { Length: > 0 } name
                        ? $"{canonical.Selector} ({name})"
                        : canonical.Selector;
                    console.MarkupLineInterpolated($"Paired and verified connection to {label} ({capabilities.Architecture}).");
                }

                return 0;
            }
            catch (ExecutionTargetException ex)
            {
                return TargetOutput.Fail(console, json, ex.Error);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(keyBytes);
            }
        }

        internal static string? ReadSecret(string prompt, bool json)
        {
            if (Console.IsInputRedirected)
            {
                return Console.In.ReadLine();
            }

            if (!json)
            {
                Console.Error.Write(prompt);
            }

            var sb = new StringBuilder();
            while (true)
            {
                var key = Console.ReadKey(intercept: true);
                if (key.Key is ConsoleKey.Enter)
                {
                    if (!json)
                    {
                        Console.Error.WriteLine();
                    }

                    return sb.ToString();
                }

                if (key.Key is ConsoleKey.Backspace)
                {
                    if (sb.Length > 0)
                    {
                        sb.Length--;
                    }
                    continue;
                }

                if (!char.IsControl(key.KeyChar))
                {
                    sb.Append(key.KeyChar);
                }
            }
        }
    }
}

internal sealed class TargetPairOutput
{
    public required ExecutionTargetScope ExecutionTarget { get; init; }
    public required string KeyId { get; init; }
    public string? Architecture { get; init; }
}

[JsonSerializable(typeof(TargetPairOutput))]
[JsonSourceGenerationOptions(
    WriteIndented = true,
    NewLine = "\n",
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
internal partial class TargetPairJsonContext : JsonSerializerContext
{
}
