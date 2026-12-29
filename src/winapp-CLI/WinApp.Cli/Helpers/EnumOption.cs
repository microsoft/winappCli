// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.CommandLine;
using System.CommandLine.Completions;
using System.CommandLine.Parsing;

namespace WinApp.Cli.Helpers;

/// <summary>
/// Configures enum-typed CLI options with case-insensitive name-only parsing,
/// lowercase help placeholders and tab completions, and user-facing error messages
/// that never expose internal .NET type names.
/// </summary>
internal static class EnumOption
{
    public static Option<TEnum> Configure<TEnum>(
        Option<TEnum> option,
        Func<ArgumentResult, string, string?>? hint = null) where TEnum : struct, Enum
    {
        var names = ConfigureMetadata<TEnum>(option);
        option.CustomParser = result =>
        {
            if (result.Tokens.Count == 0)
            {
                return default;
            }

            var raw = result.Tokens[0].Value;
            if (TryParseByName<TEnum>(raw, out var parsed))
            {
                return parsed;
            }

            result.AddError(FormatInvalidValueError(result, option.Name, names, raw, hint));
            return default;
        };
        return option;
    }

    public static Option<TEnum?> Configure<TEnum>(
        Option<TEnum?> option,
        Func<ArgumentResult, string, string?>? hint = null) where TEnum : struct, Enum
    {
        var names = ConfigureMetadata<TEnum>(option);
        option.CustomParser = result =>
        {
            if (result.Tokens.Count == 0)
            {
                return null;
            }

            var raw = result.Tokens[0].Value;
            if (TryParseByName<TEnum>(raw, out var parsed))
            {
                return parsed;
            }

            result.AddError(FormatInvalidValueError(result, option.Name, names, raw, hint));
            return null;
        };
        return option;
    }

    /// <summary>
    /// If <paramref name="parseResult"/> failed solely because a required enum option was given
    /// without a value (e.g. <c>winapp run --devtools</c>), returns a concise message listing its
    /// lowercase choices; otherwise returns <see langword="null"/>.
    /// </summary>
    internal static string? TryFormatMissingValueError(ParseResult parseResult)
    {
        foreach (var error in parseResult.Errors)
        {
            var optionResult = error.SymbolResult as OptionResult
                ?? error.SymbolResult?.Parent as OptionResult;
            if (optionResult is null || optionResult.Implicit || optionResult.Tokens.Count > 0)
            {
                continue;
            }

            var underlying = Nullable.GetUnderlyingType(optionResult.Option.ValueType) ?? optionResult.Option.ValueType;
            if (!underlying.IsEnum)
            {
                continue;
            }

            var names = Enum.GetNames(underlying).Select(static n => n.ToLowerInvariant()).ToArray();
            return $"{optionResult.Option.Name} needs a value: {FormatChoices(names)}.";
        }

        return null;
    }

    private static string[] ConfigureMetadata<TEnum>(Option option) where TEnum : struct, Enum
    {
        var names = Enum.GetNames<TEnum>().Select(static n => n.ToLowerInvariant()).ToArray();
        option.HelpName = string.Join('|', names);
        option.CompletionSources.Clear();
        option.CompletionSources.Add(ctx =>
        {
            var prefix = ctx.WordToComplete ?? string.Empty;
            return names
                .Where(n => n.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                .Select(n => new CompletionItem(n));
        });
        return names;
    }

    private static bool TryParseByName<TEnum>(string raw, out TEnum parsed) where TEnum : struct, Enum
    {
        // Match against declared enum names only so numeric strings like "0" or "1" are rejected.
        foreach (var value in Enum.GetValues<TEnum>())
        {
            if (string.Equals(value.ToString(), raw, StringComparison.OrdinalIgnoreCase))
            {
                parsed = value;
                return true;
            }
        }

        parsed = default;
        return false;
    }

    private static string FormatInvalidValueError(
        ArgumentResult result,
        string optionName,
        string[] names,
        string raw,
        Func<ArgumentResult, string, string?>? hint)
    {
        var message = $"{optionName} must be {FormatChoices(names)}, not '{raw}'.";
        if (hint?.Invoke(result, raw) is { Length: > 0 } extra)
        {
            return $"{message} {extra}";
        }

        return message;
    }

    private static string FormatChoices(string[] names) => names.Length switch
    {
        0 => string.Empty,
        1 => $"'{names[0]}'",
        2 => $"'{names[0]}' or '{names[1]}'",
        _ => $"{string.Join(", ", names[..^1].Select(static n => $"'{n}'"))} or '{names[^1]}'",
    };
}
