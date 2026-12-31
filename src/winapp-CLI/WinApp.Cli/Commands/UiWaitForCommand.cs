// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.CommandLine;
using System.CommandLine.Invocation;
using System.CommandLine.Parsing;
using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Spectre.Console;
using WinApp.Cli.Helpers;
using WinApp.Cli.Models;
using WinApp.Cli.Services;
using WinApp.Cli.Services.InteractiveDesktop;

namespace WinApp.Cli.Commands;

internal class UiWaitForCommand : Command, IShortDescription, IHelpExamples
{
    public string ShortDescription => "Wait for an element to appear, disappear, or reach a value";

    public IReadOnlyList<string> Examples { get; } =
    [
        "winapp ui wait-for \"Saved\" -a <app>",
        "winapp ui wait-for <selector> -a <app> --gone --timeout 10000",
        "winapp ui wait-for <selector> -a <app> --value \"<text>\" --contains",
    ];

    public static Option<bool> GoneOption { get; }
    public static Option<string?> ValueOption { get; }
    public static Option<bool> ContainsOption { get; }

    static UiWaitForCommand()
    {
        GoneOption = new Option<bool>("--gone")
        {
            Description = "Wait for element to disappear instead of appear"
        };

        ValueOption = new Option<string?>("--value")
        {
            Description = "Wait for element value to equal this string. Uses smart fallback (TextPattern -> ValuePattern -> Name). Combine with --property to check a specific property instead."
        };

        ContainsOption = new Option<bool>("--contains")
        {
            Description = "Use substring matching for --value instead of exact match"
        };
    }

    public UiWaitForCommand()
        : base("wait-for", "Wait for an element to appear, disappear, or reach a value. " +
               "Polls every 100 ms until the condition is met or the timeout expires.")
    {
        Arguments.Add(SharedUiOptions.SelectorArgument);
        Options.Add(SharedUiOptions.AppOption);
        Options.Add(SharedUiOptions.WindowOption);

        Options.Add(WinAppRootCommand.JsonOption);
        Options.Add(SharedUiOptions.TimeoutOption);
        Options.Add(SharedUiOptions.PropertyOption);
        Options.Add(GoneOption);
        Options.Add(ValueOption);
        Options.Add(ContainsOption);
        UiQueryOptions.AddTo(this);
    }

    public class Handler(
        IUiTargetResolver targetResolver,
        IUiAutomation uiAutomation,
        IUiSelectorParser selectorParser,
        IPollDelay pollDelay,
        IAnsiConsole ansiConsole,
        IInteractiveDesktopLock desktopLock,
        ILogger<UiWaitForCommand> logger) : UiCoordinatedAction(desktopLock, logger)
    {
        protected override string Operation => "ui wait-for";

        /// <remarks>
        /// Spec §14: <c>wait-for</c> polls UIA in the background and keeps its existing timeout scope,
        /// which starts immediately rather than after any coordination wait.
        /// </remarks>
        protected override UiTurnMode ResolveMode(ParseResult parseResult) => UiTurnMode.Observe;

        protected override int? Preflight(ParseResult parseResult)
        {
            var json = parseResult.GetValue(WinAppRootCommand.JsonOption);
            var selectorStr = parseResult.GetValue(SharedUiOptions.SelectorArgument);
            var app = parseResult.GetValue(SharedUiOptions.AppOption);
            var window = parseResult.GetValue(SharedUiOptions.WindowOption);

            if (string.IsNullOrWhiteSpace(app) && window is null)
            {
                UiErrors.MissingApp(logger, json);
                return 1;
            }

            if (!UiQueryOptions.HasQuery(parseResult, selectorStr))
            {
                UiErrors.MissingSelector(logger, "wait-for", json);
                return 1;
            }

            var propertyName = parseResult.GetValue(SharedUiOptions.PropertyOption);
            if (propertyName is not null && !UiPropertyNames.IsSupported(propertyName))
            {
                var message = $"Unknown property '{propertyName}'. Property names are case-sensitive. Omit --property from get-property to list all properties.";
                logger.LogError("{Message}", message);
                UiJsonError.Emit(json, UiJsonError.CodeInvalidArguments, message,
                    errorOut: parseResult.InvocationConfiguration.Error);
                return 1;
            }

            return UiQueryOptions.Validate(parseResult, logger, json);
        }

        protected override async Task<int> ExecuteAsync(ParseResult parseResult, IUiTurn turn, CancellationToken cancellationToken)
        {
            var json = parseResult.GetValue(WinAppRootCommand.JsonOption);
            var selectorArg = parseResult.GetValue(SharedUiOptions.SelectorArgument);
            var selectorStr = UiQueryOptions.Describe(parseResult, selectorArg);
            var app = parseResult.GetValue(SharedUiOptions.AppOption);
            var window = parseResult.GetValue(SharedUiOptions.WindowOption);
            var timeout = parseResult.GetRequiredValue(SharedUiOptions.TimeoutOption);
            var gone = parseResult.GetValue(GoneOption);
            var property = parseResult.GetValue(SharedUiOptions.PropertyOption);
            var value = parseResult.GetValue(ValueOption);
            var contains = parseResult.GetValue(ContainsOption);

            try
            {
                var uiTarget = await targetResolver.ResolveAsync(app, window, cancellationToken);
                var selector = UiQueryOptions.Parse(parseResult, selectorParser, selectorArg);
                var sw = Stopwatch.StartNew();
                string? incomplete = null;
                bool elementFound = false;
                string? lastValue = null;

                while (sw.ElapsedMilliseconds < timeout)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    incomplete = null;

                    UiElement? element;
                    try
                    {
                        element = gone && uiAutomation is Services.DevTools.DevToolsSelectorUiAutomation devTools
                            ? await devTools.FindUnlessGoneAsync(uiTarget, selector, cancellationToken)
                            : await uiAutomation.FindSingleElementAsync(uiTarget, selector, cancellationToken);
                    }
                    catch (System.Runtime.InteropServices.COMException ex) when (
                        selector.HasConstraints && ex.HResult == unchecked((int)0x80040201)) // UIA_E_ELEMENTNOTAVAILABLE
                    {
                        // A root can be replaced during traversal. Retry the selector next poll,
                        // but do not mistake an interrupted lookup for confirmed absence.
                        await pollDelay.DelayAsync(100, cancellationToken);
                        continue;
                    }
                    catch (Exception ex) when (Services.DevTools.DevToolsSelectorUiAutomation.IsIncomplete(ex))
                    {
                        // DevTools could not look at the whole app, so the element may or may not be there: look again.
                        incomplete = ex.Message;
                        await pollDelay.DelayAsync(100, cancellationToken);
                        continue;
                    }
                    catch (Exception ex) when (!selector.HasConstraints && !UiCoordinatedAction.IsCoordinationFault(ex) &&
                        !(gone && Services.DevTools.DevToolsSelectorUiAutomation.IsDevToolsFailure(ex)))
                    {
                        // Preserve unscoped polling behavior. Constrained queries return null for
                        // absence; their errors must not make --gone report a successful disappearance.
                        // Cancellation is never a lookup failure.
                        element = null;
                    }

                    if (gone)
                    {
                        if (element is null)
                        {
                            if (json)
                            {
                                var result = new UiWaitForResult { Found = false, WaitedMs = (int)sw.ElapsedMilliseconds };
                                ansiConsole.Profile.Out.Writer.WriteLine(
                                    JsonSerializer.Serialize(result, UiJsonContext.Default.UiWaitForResult));
                            }
                            else
                            {
                                logger.LogInformation("Element disappeared after {Elapsed}ms", sw.ElapsedMilliseconds);
                            }
                            return 0;
                        }
                    }
                    else if (element is not null)
                    {
                        // Check value condition
                        if (value is not null)
                        {
                            string? currentValue = null;

                            try
                            {
                                if (property is not null)
                                {
                                    // --property specified: check raw UIA property
                                    var props = await uiAutomation.GetPropertiesAsync(uiTarget, element, property, cancellationToken);
                                    if (props.TryGetValue(property, out var propValue))
                                    {
                                        currentValue = propValue?.ToString();
                                    }
                                }
                                else
                                {
                                    // No --property: use smart fallback (TextPattern → ValuePattern → Name)
                                    currentValue = await uiAutomation.GetTextAsync(uiTarget, element, cancellationToken);
                                }
                            }
                            catch (Exception ex) when (selector.HasConstraints &&
                                (ex is UiElementNotFoundException ||
                                 ex is System.Runtime.InteropServices.COMException { HResult: unchecked((int)0x80040201) }))
                            {
                                // The matched identity can disappear between lookup and the value read.
                                // Resolve the full query again, rather than reading a replacement by name.
                                elementFound = false;
                                lastValue = null;
                                await pollDelay.DelayAsync(100, cancellationToken);
                                continue;
                            }

                            var valueMatches = contains
                                ? currentValue?.Contains(value!, StringComparison.OrdinalIgnoreCase) == true
                                : string.Equals(currentValue, value, StringComparison.OrdinalIgnoreCase);

                            if (valueMatches)
                            {
                                if (json)
                                {
                                    UiElementScrubber.Scrub(element);
                                    var result = new UiWaitForResult
                                    {
                                        Found = true,
                                        WaitedMs = (int)sw.ElapsedMilliseconds,
                                        Element = element
                                    };
                                    ansiConsole.Profile.Out.Writer.WriteLine(
                                        JsonSerializer.Serialize(result, UiJsonContext.Default.UiWaitForResult));
                                }
                                else
                                {
                                    var source = property is not null ? $"{property}=" : "value=";
                                    logger.LogInformation("Element found with {Source}\"{Value}\" after {Elapsed}ms", source, value, sw.ElapsedMilliseconds);
                                }
                                return 0;
                            }
                            // Value doesn't match yet — keep polling
                            elementFound = true;
                            lastValue = currentValue;
                        }
                        else
                        {
                            if (json)
                            {
                                UiElementScrubber.Scrub(element);
                                var result = new UiWaitForResult
                                {
                                    Found = true,
                                    WaitedMs = (int)sw.ElapsedMilliseconds,
                                    Element = element
                                };
                                ansiConsole.Profile.Out.Writer.WriteLine(
                                    JsonSerializer.Serialize(result, UiJsonContext.Default.UiWaitForResult));
                            }
                            else
                            {
                                logger.LogInformation("Element found after {Elapsed}ms", sw.ElapsedMilliseconds);
                            }
                            return 0;
                        }
                    }
                    else
                    {
                        elementFound = false;
                        lastValue = null;
                    }

                    await pollDelay.DelayAsync(100, cancellationToken);
                }

                // Timeout exhausted without satisfying the condition.
                if (json)
                {
                    var result = new UiWaitForResult
                    {
                        Found = false,
                        TimedOut = true,
                        WaitedMs = (int)sw.ElapsedMilliseconds,
                    };
                    ansiConsole.Profile.Out.Writer.WriteLine(
                        JsonSerializer.Serialize(result, UiJsonContext.Default.UiWaitForResult));
                }
                else if (incomplete is not null)
                {
                    logger.LogError("Could not tell whether '{Selector}' is {State} after {Elapsed}ms: {Reason}",
                        selectorStr, gone ? "gone" : "there", sw.ElapsedMilliseconds, incomplete);
                }
                else if (elementFound && value is not null)
                {
                    var source = property ?? "value";
                    var actual = FormatValueForError(lastValue);
                    var expected = FormatValueForError(value);
                    var expectation = contains ? $"expected to contain {expected}" : $"expected {expected}";
                    logger.LogError("'{Selector}' found, but its {Source} was {Actual} ({Expectation}) after {Timeout}ms",
                        selectorStr, source, actual, expectation, timeout);
                }
                else
                {
                    logger.LogError("'{Selector}' not found after {Timeout}ms", selectorStr, timeout);
                }
                return 1;
            }
            catch (UiAmbiguousSelectorException ex)
            {
                UiErrors.AmbiguousSelector(logger, ex.Message, json, parseResult.InvocationConfiguration.Error);
                return 1;
            }
            catch (System.Runtime.InteropServices.COMException comEx)
            {
                logger.LogDebug("COM error: {HResult} {StackTrace}", comEx.HResult, comEx.StackTrace);
                UiErrors.StaleElement(logger, json, parseResult.InvocationConfiguration.Error);
                return 1;
            }
            catch (Exception ex) when (!UiCoordinatedAction.IsCoordinationFault(ex))
            {
                UiErrors.GenericError(logger, ex, json, parseResult.InvocationConfiguration.Error);
                return 1;
            }
        }

        private const int MaxErrorValueLength = 200;

        private static string FormatValueForError(string? value)
        {
            if (value is null)
            {
                return "(none)";
            }

            var singleLine = value.Replace("\r", "\\r", StringComparison.Ordinal)
                                  .Replace("\n", "\\n", StringComparison.Ordinal);
            if (singleLine.Length > MaxErrorValueLength)
            {
                var truncateLength = MaxErrorValueLength;
                if (char.IsHighSurrogate(singleLine[truncateLength - 1]))
                {
                    truncateLength--;
                }

                return $"\"{string.Concat(singleLine.AsSpan(0, truncateLength), "...")}\"";
            }

            return $"\"{singleLine}\"";
        }
    }
}
